using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CaptureHub.App.Models;
using CaptureHub.App.Services.Abstractions;
using ScreenRecorderLib;

namespace CaptureHub.App.Services;

public sealed class RealRecordingService : IRecordingService, IDisposable
{
	private sealed class ActiveAttempt
	{
		public Recorder Recorder { get; }

		public string StagingPath { get; }

		public string PublicPath { get; }

		public bool HardwarePreferred { get; }

		public Stopwatch EffectiveClock { get; } = new Stopwatch();

		public TaskCompletionSource<string?> Terminal { get; } = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

		public ActiveAttempt(Recorder recorder, string stagingPath, string publicPath, bool hardwarePreferred)
		{
			Recorder = recorder;
			StagingPath = stagingPath;
			PublicPath = publicPath;
			HardwarePreferred = hardwarePreferred;
		}
	}

	private static readonly TimeSpan FirstFrameTimeout = TimeSpan.FromSeconds(25L);

	private static readonly TimeSpan FinalizeTimeout = TimeSpan.FromSeconds(45L);

	private const long MinimumFreeBytes = 67108864L;

	private readonly ISettingsService _settingsService;

	private readonly IDirectoryRuleService _directoryRules;

	private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

	private readonly object _sync = new object();

	private readonly Timer _ticker;

	private RecordingSnapshot _snapshot = RecordingSnapshot.Idle;

	private ActiveAttempt? _active;

	private bool _lowSpaceStopping;

	private volatile bool _disposed;

	public RecordingSnapshot Snapshot
	{
		get
		{
			lock (_sync)
			{
				return _snapshot;
			}
		}
	}

	public event EventHandler<RecordingSnapshot>? SnapshotChanged;

	/// <summary>录制过程中出现的非致命提示（例如磁盘不足已自动收尾）。</summary>
	public event EventHandler<string>? NoticeRequested;


	public RealRecordingService(ISettingsService settingsService, IDirectoryRuleService directoryRules)
	{
		_settingsService = settingsService ?? throw new ArgumentNullException("settingsService");
		_directoryRules = directoryRules ?? throw new ArgumentNullException("directoryRules");
		_ticker = new Timer(OnTick, null, TimeSpan.FromMilliseconds(200L), TimeSpan.FromMilliseconds(200L));
	}

	public Task StartAsync(CancellationToken cancellationToken = default(CancellationToken))
	{
		return StartCoreAsync(null, cancellationToken);
	}

	/// <summary>V2.1：录制指定物理屏幕区域（虚拟桌面坐标）。选区必须完整位于同一台显示器内，录制输出尺寸即选区宽高。</summary>
	public Task StartRegionAsync(CaptureRegion physicalRegion, CancellationToken cancellationToken = default(CancellationToken))
	{
		if (physicalRegion.Width < 16 || physicalRegion.Height < 16 || physicalRegion.Width > 16384 || physicalRegion.Height > 16384)
		{
			throw new RecordingException($"选区尺寸 {physicalRegion.Width}×{physicalRegion.Height} 无效（每边需在 16–16384 像素之间），请重新框选。");
		}
		return StartCoreAsync(physicalRegion, cancellationToken);
	}

	private async Task StartCoreAsync(CaptureRegion? region, CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			ObjectDisposedException.ThrowIf(_disposed, this);
			RecordingSnapshot snapshot = Snapshot;
			RecordingState state = snapshot.State;
			if ((state != RecordingState.Idle && state != RecordingState.Failed) || 1 == 0)
			{
				throw new RecordingException("当前为「" + snapshot.StateLabel + "」，此时不能再次开始录制。");
			}
			if (snapshot.State == RecordingState.Failed)
			{
				Publish(RecordingSnapshot.Idle);
			}
			string publicPath;
			string stagingPath;
			try
			{
				DirectoryRuleResult directoryRuleResult = _directoryRules.Evaluate(_settingsService.Current.MediaRootPath);
				if (!directoryRuleResult.IsValid)
				{
					FailBeforeStart("保存位置无效：" + directoryRuleResult.ErrorMessage + " 请打开设置重新选择媒体根目录。");
					return;
				}
				string videosPath = directoryRuleResult.VideosPath;
				Directory.CreateDirectory(videosPath);
				RecordingSettings options = _settingsService.Current.Recording ?? RecordingSettings.Default;
				long reserveBytes = Math.Max(128, options.StorageReserveMb) * 1048576L;
				long minimumStartBytes = reserveBytes + MinimumFreeBytes;
				long availableBytes = StorageSpace.GetAvailableFreeBytes(videosPath);
				if (availableBytes < minimumStartBytes)
				{
					FailBeforeStart($"磁盘空间不足：{videosPath} 仅剩 {FormatBytes(availableBytes)}，至少需要保留 {FormatBytes(reserveBytes)} 的磁盘余量，并留出 {FormatBytes(MinimumFreeBytes)} 的录制缓冲（共 {FormatBytes(minimumStartBytes)}）。请清理空间或更改保存位置。");
					return;
				}
				publicPath = BuildUniquePublicPath(videosPath, DateTime.Now);
				stagingPath = Path.Combine(videosPath, $".capturehub-recording-{Guid.NewGuid():N}.mp4");
			}
			catch (Exception ex) when (((ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException) ? 1 : 0) != 0)
			{
				FailBeforeStart("无法准备视频保存目录：" + ex.Message);
				return;
			}
			List<string> failures = new List<string>();
			bool[] encodingModes = (_settingsService.Current.Recording ?? RecordingSettings.Default).PreferHardwareEncoding
				? new bool[2] { true, false }
				: new bool[1] { false };
			foreach (bool useHardware in encodingModes)
			{
				cancellationToken.ThrowIfCancellationRequested();
				ActiveAttempt attempt = null;
				try
				{
					attempt = CreateAttempt(useHardware, stagingPath, publicPath, region);
					await WaitForFirstFrameAsync(attempt, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
					lock (_sync)
					{
						if (_disposed)
						{
							throw new ObjectDisposedException("RealRecordingService");
						}
						_active = attempt;
						_lowSpaceStopping = false;
						_snapshot = new RecordingSnapshot(RecordingState.Recording, TimeSpan.Zero);
					}
					Publish(_snapshot);
					MonitorActiveAttemptAsync(attempt);
					return;
				}
				catch (OperationCanceledException)
				{
					ReleaseFailedAttempt(attempt, stagingPath);
					Publish(RecordingSnapshot.Idle);
					throw;
				}
				catch (Exception ex3) when (!(ex3 is OutOfMemoryException) && !(ex3 is StackOverflowException))
				{
					ReleaseFailedAttempt(attempt, stagingPath);
					failures.Add((useHardware ? "硬件编码优先" : "软件 H.264 回退") + "：" + ShortError(ex3));
				}
			}
			string text = string.Join("；", failures);
			FailBeforeStart("无法开始录屏。" + text + "。请确认当前显示器和扬声器处于可用状态，或尝试结束占用编码器/音频设备的程序后重试。");
		}
		finally
		{
			_gate.Release();
		}
	}

	public async Task PauseAsync(CancellationToken cancellationToken = default(CancellationToken))
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			ActiveAttempt activeAttempt = RequireActive(RecordingState.Recording, "暂停录制");
			try
			{
				activeAttempt.Recorder.Pause();
			}
			catch (Exception exception)
			{
				string reason = "暂停录制失败：" + ShortError(exception) + "。请尝试结束并保存当前录像。";
				throw await AbortActiveAsync(activeAttempt, reason).ConfigureAwait(continueOnCapturedContext: false);
			}
			activeAttempt.EffectiveClock.Stop();
			Publish(new RecordingSnapshot(RecordingState.Paused, activeAttempt.EffectiveClock.Elapsed));
		}
		finally
		{
			_gate.Release();
		}
	}

	public async Task ResumeAsync(CancellationToken cancellationToken = default(CancellationToken))
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			ActiveAttempt activeAttempt = RequireActive(RecordingState.Paused, "继续录制");
			try
			{
				activeAttempt.Recorder.Resume();
			}
			catch (Exception exception)
			{
				string reason = "恢复录制失败：" + ShortError(exception) + "。已录制的临时数据会尽量保留。";
				throw await AbortActiveAsync(activeAttempt, reason).ConfigureAwait(continueOnCapturedContext: false);
			}
			activeAttempt.EffectiveClock.Start();
			Publish(new RecordingSnapshot(RecordingState.Recording, activeAttempt.EffectiveClock.Elapsed));
		}
		finally
		{
			_gate.Release();
		}
	}

	public async Task<RecordingResult> StopAsync(CancellationToken cancellationToken = default(CancellationToken))
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			RecordingSnapshot snapshot = Snapshot;
			if (!snapshot.IsSessionActive)
			{
				throw new RecordingException("当前为「" + snapshot.StateLabel + "」，此时没有可结束的录像。");
			}
			ActiveAttempt attempt = RequireActive(snapshot.State, "结束录制");
			attempt.EffectiveClock.Stop();
			TimeSpan finalElapsed = attempt.EffectiveClock.Elapsed;
			Publish(new RecordingSnapshot(RecordingState.Finishing, finalElapsed));
			try
			{
				attempt.Recorder.Stop();
			}
			catch (Exception exception)
			{
				throw await FinalizeFailedAsync(attempt, finalElapsed, "结束录制失败：" + ShortError(exception)).ConfigureAwait(continueOnCapturedContext: false);
			}
			if (await Task.WhenAny(attempt.Terminal.Task, Task.Delay(FinalizeTimeout)).ConfigureAwait(continueOnCapturedContext: false) != attempt.Terminal.Task)
			{
				throw await FinalizeFailedAsync(attempt, finalElapsed, "编码器在限定时间内没有完成封装，临时数据已尽量保留。").ConfigureAwait(continueOnCapturedContext: false);
			}
			string text = await attempt.Terminal.Task.ConfigureAwait(continueOnCapturedContext: false);
			if (!string.IsNullOrWhiteSpace(text))
			{
				throw await FinalizeFailedAsync(attempt, finalElapsed, "编码器结束异常：" + text).ConfigureAwait(continueOnCapturedContext: false);
			}
			RecordingSettings quality = _settingsService.Current.Recording ?? RecordingSettings.Default;
			bool audioRequested = quality.CaptureSystemAudio || quality.CaptureMicrophone;
			Mp4Inspection mp4Inspection = Mp4Inspector.Inspect(attempt.StagingPath, audioRequested);
			if (!mp4Inspection.IsValid)
			{
				throw await FinalizeFailedAsync(attempt, finalElapsed, "视频封装或完整性检查未通过：" + mp4Inspection.ErrorMessage).ConfigureAwait(continueOnCapturedContext: false);
			}
			string finalPath;
			try
			{
				finalPath = (File.Exists(attempt.PublicPath) ? BuildUniquePublicPath(Path.GetDirectoryName(attempt.PublicPath), DateTime.Now) : attempt.PublicPath);
				File.Move(attempt.StagingPath, finalPath, overwrite: false);
			}
			catch (Exception ex) when (((ex is IOException || ex is UnauthorizedAccessException) ? 1 : 0) != 0)
			{
				throw await FinalizeFailedAsync(attempt, finalElapsed, "视频已经录制，但写入最终文件名失败：" + ex.Message).ConfigureAwait(continueOnCapturedContext: false);
			}
			long length = new FileInfo(finalPath).Length;
			lock (_sync)
			{
				if (_active == attempt)
				{
					_active = null;
				}
				_snapshot = RecordingSnapshot.Idle;
			}
			SafeDisposeRecorder(attempt.Recorder);
			Publish(RecordingSnapshot.Idle);
			string videoCodecs = string.Join(" + ", mp4Inspection.VideoCodecs.Distinct());
			string audioCodecs = mp4Inspection.AudioCodecs.Count > 0 ? " + " + string.Join(" + ", mp4Inspection.AudioCodecs.Distinct()) : " + 无音频";
			string summary = $"{videoCodecs}{audioCodecs} · {quality.FrameRate} FPS · {mp4Inspection.Width}×{mp4Inspection.Height} · {quality.BitrateMbps} Mbps";
			return new RecordingResult(Path.GetFileName(finalPath), finalElapsed, finalPath, length, summary);
		}
		finally
		{
			_gate.Release();
		}
	}

	public async Task FailAsync(string reason, CancellationToken cancellationToken = default(CancellationToken))
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			ActiveAttempt activeAttempt = RequireActive(Snapshot.State, "注入编码异常");
			activeAttempt.EffectiveClock.Stop();
			await AbortActiveAsync(activeAttempt, reason).ConfigureAwait(continueOnCapturedContext: false);
		}
		finally
		{
			_gate.Release();
		}
	}

	public async Task ResetAsync(CancellationToken cancellationToken = default(CancellationToken))
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			if (Snapshot.State != RecordingState.Failed)
			{
				throw new RecordingException("当前没有需要清除的录制失败状态。");
			}
			Publish(RecordingSnapshot.Idle);
		}
		finally
		{
			_gate.Release();
		}
	}

	public void Dispose()
	{
		ActiveAttempt active;
		lock (_sync)
		{
			if (_disposed)
			{
				return;
			}
			_disposed = true;
			active = _active;
			_active = null;
		}
		_ticker.Dispose();
		if (active != null)
		{
			active.EffectiveClock.Stop();
			try
			{
				active.Recorder.Stop();
				active.Terminal.Task.Wait(TimeSpan.FromSeconds(10L));
			}
			catch
			{
			}
			SafeDisposeRecorder(active.Recorder);
		}
		_gate.Dispose();
	}

	private ActiveAttempt CreateAttempt(bool useHardware, string stagingPath, string publicPath, CaptureRegion? region)
	{
		RecordingSettings recording = _settingsService.Current.Recording ?? RecordingSettings.Default;
		bool systemAudio = recording.CaptureSystemAudio;
		bool microphone = recording.CaptureMicrophone;
		bool audioRequested = systemAudio || microphone;
		AudioOptions audioOptions = new AudioOptions
		{
			IsAudioEnabled = audioRequested,
			Bitrate = AudioBitrate.bitrate_192kbps,
			Channels = AudioChannels.Stereo
		};
		if (systemAudio)
		{
			LoopbackAudioSource loopback = LoopbackAudioSource.Default ?? throw new RecordingException("已启用系统声音，但未找到可用的系统声音回放设备（WASAPI Loopback）");
			audioOptions.AudioSources.Add(loopback);
		}
		if (microphone)
		{
			CaptureAudioSource capture = CaptureAudioSource.Default ?? throw new RecordingException("已启用麦克风，但未找到可用的默认录音设备");
			audioOptions.AudioSources.Add(capture);
		}
		List<RecordableDisplay> displays = Recorder.GetDisplays();
		if (displays.Count == 0)
		{
			throw new RecordingException("Windows Graphics Capture 未找到可录制的主显示器");
		}
		RecordableDisplay recordableDisplay = displays[0];
		if (region.HasValue)
		{
			CaptureRegion selected = region.Value;
			DisplayTopology.MonitorEntry? monitor = DisplayTopology.FindContaining(selected)
				?? throw new RecordingException($"选区 {selected.Width}×{selected.Height} 未完整落在同一台显示器内（可能跨越了多屏或超出屏幕边界），请重新框选。");
			RecordableDisplay? matched = displays.FirstOrDefault(d => string.Equals(d.DeviceName, monitor.DeviceName, StringComparison.OrdinalIgnoreCase));
			if (matched != null)
			{
				recordableDisplay = matched;
			}
			int relativeLeft = selected.X - monitor.Left;
			int relativeTop = selected.Y - monitor.Top;
			recordableDisplay.SourceRect = new ScreenRect(relativeLeft, relativeTop, selected.Width, selected.Height);
			recordableDisplay.OutputSize = new ScreenSize(selected.Width, selected.Height);
		}
		recordableDisplay.RecorderApi = RecorderApi.WindowsGraphicsCapture;
		recordableDisplay.IsCursorCaptureEnabled = recording.CaptureCursor;
		recordableDisplay.IsBorderRequired = false;
		RecorderOptions recorderOptions = new RecorderOptions();
		recorderOptions.AudioOptions = audioOptions;
		recorderOptions.SourceOptions = new SourceOptions();
		recorderOptions.VideoEncoderOptions = new VideoEncoderOptions
		{
			Encoder = new H264VideoEncoder
			{
				BitrateMode = H264BitrateControlMode.CBR,
				EncoderProfile = H264Profile.High
			},
			IsHardwareEncodingEnabled = useHardware,
			Framerate = recording.FrameRate,
			Bitrate = recording.BitrateMbps * 1000000,
			Quality = 70,
			IsFixedFramerate = true,
			IsMp4FastStartEnabled = false,
			IsFragmentedMp4Enabled = false,
			IsLowLatencyEnabled = false,
			IsThrottlingDisabled = false
		};
		recorderOptions.OutputOptions = new OutputOptions
		{
			RecorderMode = RecorderMode.Video
		};
		recorderOptions.MouseOptions = new MouseOptions
		{
			MouseClickDetectionMode = MouseDetectionMode.Polling
		};
		recorderOptions.SourceOptions.RecordingSources.Add(recordableDisplay);
		Recorder recorder = Recorder.CreateRecorder(recorderOptions);
		ActiveAttempt attempt = new ActiveAttempt(recorder, stagingPath, publicPath, useHardware);
		recorder.OnRecordingComplete += delegate
		{
			attempt.Terminal.TrySetResult(null);
		};
		recorder.OnRecordingFailed += delegate(object? _, RecordingFailedEventArgs args)
		{
			attempt.Terminal.TrySetResult(string.IsNullOrWhiteSpace(args.Error) ? "原生编码器报告未知错误" : args.Error);
		};
		recorder.Record(stagingPath);
		return attempt;
	}

	private async Task WaitForFirstFrameAsync(ActiveAttempt attempt, CancellationToken cancellationToken)
	{
		Stopwatch deadline = Stopwatch.StartNew();
		while (true)
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (attempt.Terminal.Task.IsCompleted)
			{
				string text = await attempt.Terminal.Task.ConfigureAwait(continueOnCapturedContext: false);
				throw new RecordingException(string.IsNullOrWhiteSpace(text) ? "编码器在首帧到达前停止" : text);
			}
			if (attempt.Recorder.CurrentFrameNumber >= 1)
			{
				attempt.EffectiveClock.Start();
				return;
			}
			if (deadline.Elapsed >= FirstFrameTimeout)
			{
				break;
			}
			await Task.Delay(80, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		}
		throw new TimeoutException($"{FirstFrameTimeout.TotalSeconds:0} 秒内未收到首帧");
	}

	private async Task MonitorActiveAttemptAsync(ActiveAttempt attempt)
	{
		string text = await attempt.Terminal.Task.ConfigureAwait(continueOnCapturedContext: false);
		if (text != null)
		{
			await AbortActiveAsync(attempt, "录制过程中编码器异常：" + text).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	private async Task<RecordingException> AbortActiveAsync(ActiveAttempt attempt, string reason)
	{
		attempt.EffectiveClock.Stop();
		TimeSpan elapsed = attempt.EffectiveClock.Elapsed;
		lock (_sync)
		{
			if (_active != attempt)
			{
				return new RecordingException(reason);
			}
			_active = null;
			_snapshot = new RecordingSnapshot(RecordingState.Failed, elapsed, WithPartialDataNotice(reason, attempt.StagingPath));
		}
		Publish(_snapshot);
		Task.Run(delegate
		{
			SafeDisposeRecorder(attempt.Recorder, requestStop: true);
			IncompleteRecordingStore.Archive(attempt.StagingPath, Path.GetDirectoryName(attempt.PublicPath) ?? string.Empty);
		});
		await Task.CompletedTask.ConfigureAwait(continueOnCapturedContext: false);
		return new RecordingException(reason);
	}

	private async Task<RecordingException> FinalizeFailedAsync(ActiveAttempt attempt, TimeSpan elapsed, string reason)
	{
		lock (_sync)
		{
			if (_active == attempt)
			{
				_active = null;
			}
			_snapshot = new RecordingSnapshot(RecordingState.Failed, elapsed, WithPartialDataNotice(reason, attempt.StagingPath));
		}
		Publish(_snapshot);
		Task.Run(delegate
		{
			SafeDisposeRecorder(attempt.Recorder, requestStop: true);
			IncompleteRecordingStore.Archive(attempt.StagingPath, Path.GetDirectoryName(attempt.PublicPath) ?? string.Empty);
		});
		await Task.CompletedTask.ConfigureAwait(continueOnCapturedContext: false);
		return new RecordingException(reason);
	}

	private static string WithPartialDataNotice(string reason, string stagingPath)
	{
		try
		{
			if (File.Exists(stagingPath) && new FileInfo(stagingPath).Length > 0)
			{
				return reason + " 未完成封装的数据会保留到 Videos\\Incomplete 目录（可能缺少 MP4 索引，尚未恢复为可播放视频，可尝试用播放器或修复工具恢复）。";
			}
		}
		catch (IOException)
		{
		}
		return reason;
	}

	private ActiveAttempt RequireActive(RecordingState expected, string operation)
	{
		lock (_sync)
		{
			ObjectDisposedException.ThrowIf(_disposed, this);
			if (_snapshot.State != expected || _active == null)
			{
				throw new RecordingException($"当前为「{_snapshot.StateLabel}」，此时不能{operation}。");
			}
			return _active;
		}
	}

	private void ReleaseFailedAttempt(ActiveAttempt? attempt, string stagingPath)
	{
		if (attempt != null)
		{
			SafeDisposeRecorder(attempt.Recorder, attempt.Recorder.CurrentFrameNumber >= 1);
		}
		try
		{
			if (File.Exists(stagingPath))
			{
				File.Delete(stagingPath);
			}
		}
		catch (Exception ex) when (((ex is IOException || ex is UnauthorizedAccessException) ? 1 : 0) != 0)
		{
		}
	}

	private static void SafeDisposeRecorder(Recorder recorder, bool requestStop = false)
	{
		try
		{
			if (requestStop)
			{
				recorder.Stop();
			}
		}
		catch
		{
		}
		try
		{
			recorder.Dispose();
		}
		catch
		{
		}
	}

	private void FailBeforeStart(string reason)
	{
		Publish(new RecordingSnapshot(RecordingState.Failed, TimeSpan.Zero, reason));
	}

	private void Publish(RecordingSnapshot snapshot)
	{
		lock (_sync)
		{
			_snapshot = snapshot;
		}
		if (!_disposed)
		{
			this.SnapshotChanged?.Invoke(this, snapshot);
		}
	}

		private void OnTick(object? state)
		{
			RecordingSnapshot? recordingSnapshot = null;
			bool lowSpaceStop = false;
			lock (_sync)
			{
				if (_disposed || _snapshot.State != RecordingState.Recording || _active == null)
				{
					return;
				}
				TimeSpan elapsed = _active.EffectiveClock.Elapsed;
				RecordingSnapshot updated = _snapshot with
				{
					Elapsed = elapsed
				};
				if (updated != _snapshot)
				{
					_snapshot = updated;
					recordingSnapshot = updated;
				}
				if (!_lowSpaceStopping)
				{
					long reserveBytes = Math.Max(128, (_settingsService.Current.Recording ?? RecordingSettings.Default).StorageReserveMb) * 1048576L;
					try
					{
						string directory = Path.GetDirectoryName(_active.StagingPath) ?? _active.StagingPath;
						if (StorageSpace.GetAvailableFreeBytes(directory) < reserveBytes)
						{
							_lowSpaceStopping = true;
							lowSpaceStop = true;
						}
					}
					catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
					{
					}
				}
			}
			if (lowSpaceStop)
			{
				_ = Task.Run(AutoStopForLowSpaceAsync);
			}
			if (recordingSnapshot != null && !_disposed)
			{
				this.SnapshotChanged?.Invoke(this, recordingSnapshot);
			}
		}
	
		private async Task AutoStopForLowSpaceAsync()
		{
			try
			{
				RecordingResult result = await StopAsync().ConfigureAwait(continueOnCapturedContext: false);
				NoticeRequested?.Invoke(this, "磁盘剩余空间已低于保留值，录制已自动安全收尾并保存：" + result.DisplayFileName);
			}
			catch (RecordingException)
			{
				// 用户恰好同时手动结束时，StopAsync 已经完成收尾，这里不重复提示。
			}
			catch (Exception ex)
			{
				NoticeRequested?.Invoke(this, "磁盘剩余空间过低，自动结束录制时出现问题：" + ShortError(ex));
			}
			finally
			{
				lock (_sync)
				{
					_lowSpaceStopping = false;
				}
			}
		}
	
		/// <summary>应用启动时整理上次异常退出遗留的暂存文件，返回归档数量。</summary>
		public int SweepIncompleteRecordings()
		{
			try
			{
				DirectoryRuleResult dir = _directoryRules.Evaluate(_settingsService.Current.MediaRootPath);
				return dir.IsValid ? IncompleteRecordingStore.Sweep(dir.VideosPath) : 0;
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
			{
				return 0;
			}
		}
	

	internal static string BuildUniquePublicPath(string directory, DateTime timestamp)
	{
		string text = $"Recording_{timestamp:yyyyMMdd_HHmmss}";
		string text2 = Path.Combine(directory, text + ".mp4");
		int num = 2;
		while (File.Exists(text2))
		{
			text2 = Path.Combine(directory, $"{text}_{num}.mp4");
			num++;
		}
		return text2;
	}

	private static string FormatBytes(long bytes)
	{
		return $"{(double)bytes / 1048576.0:0.0} MB";
	}

	private static string ShortError(Exception exception)
	{
		string text = exception.Message.Replace("\r", " ").Replace("\n", " ").Trim();
		if (!string.IsNullOrWhiteSpace(text))
		{
			return text;
		}
		return exception.GetType().Name;
	}
}
