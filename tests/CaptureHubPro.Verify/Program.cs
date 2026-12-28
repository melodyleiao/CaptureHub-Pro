using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CaptureHub.App.Models;
using CaptureHub.App.Services;
using CaptureHub.App.Services.Abstractions;
using CaptureHub.App.ViewModels;
using CaptureHub.App.Views;

namespace CaptureHubPro.Verify;

internal static class Program
{
    private static int _passed;
    private static readonly List<string> Failures = new();

    [STAThread]
    private static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "--tests";
        string workDir = args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "capturehub-verify-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        try
        {
            return mode switch
            {
                "--tests" => RunLogicTests(workDir),
                "--smoke" => RunSmoke(workDir).GetAwaiter().GetResult(),
                "--snapshots" => RunSnapshots(workDir),
                "--region-e2e" => RunRegionE2E(workDir).GetAwaiter().GetResult(),
                "--hotkey-e2e" => RunHotkeyE2E(workDir),
                _ => Usage()
            };
        }
        catch (Exception ex)
        {
            Console.WriteLine("FATAL: " + ex);
            return 99;
        }
    }

    private static int Usage()
    {
        Console.WriteLine("usage: CaptureHubPro.Verify --tests|--smoke|--snapshots <workdir>");
        return 2;
    }

    // ------------------------------------------------------------------ assertions
    private static void Check(string name, bool condition, string detail = "")
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine("PASS  " + name + (detail.Length > 0 ? " :: " + detail : ""));
        }
        else
        {
            Failures.Add(name + (detail.Length > 0 ? " :: " + detail : ""));
            Console.WriteLine("FAIL  " + name + (detail.Length > 0 ? " :: " + detail : ""));
        }
    }

    // ------------------------------------------------------------------ logic tests
    private static int RunLogicTests(string workDir)
    {
        foreach (string name in new[] { "settings", "media", "AppRoot", "capture-media", "shot-media", "mp4" })
        {
            string dir = Path.Combine(workDir, name);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        foreach (string name in new[] { "shot-settings.json", "vm-settings.json", "afile.txt" })
        {
            string file = Path.Combine(workDir, name);
            if (File.Exists(file)) File.Delete(file);
        }
        string ruleRoot = Path.Combine(workDir, "AppRoot");
        Directory.CreateDirectory(ruleRoot);
        Directory.CreateDirectory(Path.Combine(workDir, "media"));
        var rules = new DirectoryRuleService(ruleRoot);

        Check("DIR-01 empty rejected", !rules.Evaluate("").IsValid);
        Check("DIR-02 relative rejected", !rules.Evaluate("media").IsValid);
        Check("DIR-03 drive root rejected", !rules.Evaluate(@"D:\").IsValid);
        Check("DIR-04 app dir rejected", !rules.Evaluate(ruleRoot).IsValid);
        Check("DIR-05 nested-in-app rejected", !rules.Evaluate(Path.Combine(ruleRoot, "sub")).IsValid);
        Check("DIR-06 parent-of-app rejected", !rules.Evaluate(Path.GetDirectoryName(ruleRoot)!).IsValid);
        string media = Path.Combine(workDir, "media");
        var ok = rules.Evaluate(media + Path.DirectorySeparatorChar + ".." + Path.DirectorySeparatorChar + "media");
        Check("DIR-07 valid path normalized", ok.IsValid && ok.NormalizedRoot.Equals(media, StringComparison.OrdinalIgnoreCase) && ok.PhotosPath == Path.Combine(media, "Photos") && ok.VideosPath == Path.Combine(media, "Videos"), ok.ErrorMessage ?? ok.NormalizedRoot);
        File.WriteAllText(Path.Combine(workDir, "afile.txt"), "x");
        Check("DIR-08 existing file rejected", !rules.Evaluate(Path.Combine(workDir, "afile.txt")).IsValid);
        Check("DIR-09 invalid characters rejected", !rules.Evaluate(Path.Combine(workDir, "bad*dir")).IsValid);

        var validator = new HotkeyValidationService();
        Check("HK-01 defaults valid", validator.Validate(HotkeySettings.Default).IsValid);
        var duplicate = new HotkeySettings(new HotkeyGesture(Key.F10, ModifierKeys.Control), new HotkeyGesture(Key.F10, ModifierKeys.Control), HotkeySettings.Default.TogglePause);
        var dupResult = validator.Validate(duplicate);
        Check("HK-02 duplicate detected", !dupResult.IsValid && dupResult.Errors.ContainsKey(HotkeyAction.Screenshot) && dupResult.Errors.ContainsKey(HotkeyAction.ToggleRecording));
        Check("HK-03 Alt+Tab reserved", !validator.Validate(new HotkeySettings(new HotkeyGesture(Key.Tab, ModifierKeys.Alt), HotkeySettings.Default.ToggleRecording, HotkeySettings.Default.TogglePause)).IsValid);
        Check("HK-04 modifier-only rejected", !validator.Validate(new HotkeySettings(new HotkeyGesture(Key.LWin, ModifierKeys.None), HotkeySettings.Default.ToggleRecording, HotkeySettings.Default.TogglePause)).IsValid);
        Check("HK-05 bare Esc rejected", !validator.Validate(new HotkeySettings(new HotkeyGesture(Key.Escape, ModifierKeys.None), HotkeySettings.Default.ToggleRecording, HotkeySettings.Default.TogglePause)).IsValid);
        Check("HK-06 display text", HotkeyDisplay.Format(new HotkeyGesture(Key.F10, ModifierKeys.Control | ModifierKeys.Shift)) == "Ctrl+Shift+F10");

        // ---------- settings persistence
        string settingsDir = Path.Combine(workDir, "settings");
        Directory.CreateDirectory(settingsDir);
        string settingsPath = Path.Combine(settingsDir, "settings.json");
        var svc = new JsonSettingsService(settingsPath, validator, rules);
        Check("SET-01 missing file gives defaults without warning", svc.RecoveryWarning == null && svc.Current.Recording.FrameRate == 30 && svc.Current.Screenshot.Scope == ScreenshotScope.PrimaryMonitor);

        // V1 format: no Recording/Screenshot properties, numeric-free because V1 had none of these enums.
        string v1Json = "{\n  \"Hotkeys\": {\n    \"Screenshot\": {\"Key\": " + (int)Key.F10 + ", \"Modifiers\": 0},\n    \"ToggleRecording\": {\"Key\": " + (int)Key.F12 + ", \"Modifiers\": 0},\n    \"TogglePause\": {\"Key\": " + (int)Key.Space + ", \"Modifiers\": 0}\n  },\n  \"MediaRootPath\": " + JsonSerializer.Serialize(media) + "\n}";
        File.WriteAllText(settingsPath, v1Json);
        var migrated = new JsonSettingsService(settingsPath, validator, rules);
        Check("SET-02 V1 settings.json migrates", migrated.RecoveryWarning == null && migrated.Current.Hotkeys.Screenshot.Key == Key.F10 && migrated.Current.Recording == RecordingSettings.Default && migrated.Current.Screenshot == ScreenshotSettings.Default, migrated.RecoveryWarning ?? "");

        var custom = migrated.Current with
        {
            Recording = new RecordingSettings { FrameRate = 60, BitrateMbps = 20, StorageReserveMb = 1024, CaptureSystemAudio = true, CaptureMicrophone = true, CaptureCursor = false, PreferHardwareEncoding = false },
            Screenshot = new ScreenshotSettings { Scope = ScreenshotScope.AllMonitors, CaptureCursor = false }
        };
        migrated.SaveAsync(custom).GetAwaiter().GetResult();
        string savedJson = File.ReadAllText(settingsPath);
        Check("SET-03 enum persisted as readable string", savedJson.Contains("\"AllMonitors\"") && savedJson.Contains("\"FrameRate\": 60") && savedJson.Contains("\"CaptureMicrophone\": true"));
        var reloaded = new JsonSettingsService(settingsPath, validator, rules);
        Check("SET-04 round-trip all options", reloaded.Current.Recording == custom.Recording && reloaded.Current.Screenshot == custom.Screenshot && reloaded.Current.MediaRootPath == custom.MediaRootPath);

        // second save creates .bak of previous content
        var second = reloaded.Current with { Recording = reloaded.Current.Recording with { FrameRate = 15 } };
        reloaded.SaveAsync(second).GetAwaiter().GetResult();
        Check("SET-05 .bak created on overwrite", File.Exists(settingsPath + ".bak"));
        var afterSecond = new JsonSettingsService(settingsPath, validator, rules);
        Check("SET-06 latest wins", afterSecond.Current.Recording.FrameRate == 15);

        // invalid values rejected without changing Current
        bool threw = false;
        try { afterSecond.SaveAsync(afterSecond.Current with { Recording = afterSecond.Current.Recording with { FrameRate = 24 } }).GetAwaiter().GetResult(); } catch (InvalidOperationException) { threw = true; }
        Check("SET-07 invalid frame rate rejected", threw && afterSecond.Current.Recording.FrameRate == 15);
        threw = false;
        try { afterSecond.SaveAsync(afterSecond.Current with { Recording = afterSecond.Current.Recording with { BitrateMbps = 999 } }).GetAwaiter().GetResult(); } catch (InvalidOperationException) { threw = true; }
        Check("SET-08 invalid bitrate rejected", threw);

        // corrupt main -> recover from .bak (which holds previous save: 60 fps + custom options)
        File.WriteAllText(settingsPath, "{ this is not json");
        var recovered = new JsonSettingsService(settingsPath, validator, rules);
        Check("SET-09 corrupt main recovers from backup", recovered.RecoveryWarning != null && recovered.RecoveryWarning.Contains("备份") && recovered.Current.Recording.FrameRate == 60 && recovered.Current.Screenshot.Scope == ScreenshotScope.AllMonitors, recovered.RecoveryWarning ?? "");
        var healed = new JsonSettingsService(settingsPath, validator, rules);
        Check("SET-10 self-heal writes valid main again", healed.RecoveryWarning == null && healed.Current.Recording.FrameRate == 60);

        // corrupt both -> defaults + warning
        File.WriteAllText(settingsPath, "!!!");
        File.WriteAllText(settingsPath + ".bak", "also broken");
        var bothBad = new JsonSettingsService(settingsPath, validator, rules);
        Check("SET-11 both corrupt -> defaults with warning", bothBad.RecoveryWarning != null && bothBad.Current.Recording == RecordingSettings.Default && bothBad.RecoveryWarning.Contains("默认"), bothBad.RecoveryWarning ?? "");

        // ---------- incomplete store
        string videos = Path.Combine(workDir, "capture-media", "Videos");
        Directory.CreateDirectory(videos);
        string staging = Path.Combine(videos, ".capturehub-recording-0123456789abcdef0123456789abcdef.mp4");
        File.WriteAllBytes(staging, new byte[4096]);
        string archived = IncompleteRecordingStore.Archive(staging, videos);
        Check("INC-01 partial file archived", archived != null && File.Exists(archived) && !File.Exists(staging) && archived!.Contains("Incomplete") && Path.GetFileName(archived).StartsWith("Recording_incomplete_") && new FileInfo(archived).Length == 4096, archived ?? "null");
        string zero = Path.Combine(videos, ".capturehub-recording-ffffffffffffffffffffffffffffffff.mp4");
        File.WriteAllBytes(zero, Array.Empty<byte>());
        Check("INC-02 zero-byte staging cleaned", IncompleteRecordingStore.Archive(zero, videos) == null && !File.Exists(zero));
        for (int i = 0; i < 3; i++) File.WriteAllBytes(Path.Combine(videos, $".capturehub-recording-{i:D8}-abcd.mp4"), new byte[] { 1, 2, 3, 4 });
        int swept = IncompleteRecordingStore.Sweep(videos);
        Check("INC-03 startup sweep archives leftovers", swept == 3 && Directory.GetFiles(videos, ".capturehub-recording-*.mp4").Length == 0);
        Check("INC-04 startup sweep ignores normal videos", File.Exists(Path.Combine(videos, "Recording_normal.mp4")) == false && IncompleteRecordingStore.Sweep(videos) == 0);

        // ---------- screenshot service with fake source
        var fake = new FakeCaptureSource();
        string shotRoot = Path.Combine(workDir, "shot-media");
        Directory.CreateDirectory(shotRoot);
        string shotSettingsPath = Path.Combine(workDir, "shot-settings.json");
        var shotSettings = new JsonSettingsService(shotSettingsPath, validator, rules);
        shotSettings.SaveAsync(new AppSettings(HotkeySettings.Default, shotRoot) { Screenshot = new ScreenshotSettings { Scope = ScreenshotScope.AllMonitors, CaptureCursor = false } }).GetAwaiter().GetResult();
        using (var shotService = new ScreenshotService(fake, shotSettings, rules))
        {
            ScreenshotResult r = shotService.CaptureAsync().GetAwaiter().GetResult();
            byte[] png = File.ReadAllBytes(r.FilePath!);
            Check("SHOT-01 png saved and verified", r.FilePath!.EndsWith(".png") && png.Length == r.FileSizeBytes && png[0] == 0x89 && png[1] == 0x50 && png[2] == 0x4E && png[3] == 0x47);
            Check("SHOT-02 pixel dimensions reported", r.PixelWidth == 64 && r.PixelHeight == 48);
            Check("SHOT-03 V2 settings forwarded to capture source", fake.LastOptions != null && fake.LastOptions!.Scope == ScreenshotScope.AllMonitors && fake.LastOptions.CaptureCursor == false && fake.Calls == 1);
            ScreenshotResult r2 = shotService.CaptureAsync().GetAwaiter().GetResult();
            Check("SHOT-04 same-second collision produces second file", r2.FilePath != r.FilePath && File.Exists(r2.FilePath!));
        }
        var badRootSettings = shotSettings.Current with { MediaRootPath = shotRoot };
        using (var failing = new ScreenshotService(new ThrowingCaptureSource(), shotSettings, rules))
        {
            try { failing.CaptureAsync().GetAwaiter().GetResult(); Check("SHOT-05 capture failure surfaced", false); }
            catch (ScreenshotException ex) { Check("SHOT-05 capture failure surfaced", ex.Code == ScreenshotErrorCode.CaptureFailed && ex.Message.Contains("屏幕画面采集失败")); }
        }

        // ---------- SettingsViewModel integration
        var vmSettingsPath = Path.Combine(workDir, "vm-settings.json");
        var vmSettings = new JsonSettingsService(vmSettingsPath, validator, rules);
        var vm = new SettingsViewModel(vmSettings, validator, rules, new FakeFolderPicker());
        vm.DraftFrameRate = 60;
        vm.DraftBitrateMbps = 20;
        vm.DraftStorageReserveMb = 2048;
        vm.DraftCaptureSystemAudio = true;
        vm.DraftCaptureMicrophone = true;
        vm.DraftCaptureCursor = false;
        vm.DraftPreferHardware = false;
        vm.DraftScreenshotScope = ScreenshotScope.CursorMonitor;
        vm.DraftScreenshotCursor = true;
        bool applied = false;
        vm.Applied += (_, _) => applied = true;
        vm.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
        Check("VM-01 save applies and persists options", applied && vmSettings.Current.Recording.FrameRate == 60 && vmSettings.Current.Recording.CaptureMicrophone && !vmSettings.Current.Recording.CaptureCursor && vmSettings.Current.Screenshot.Scope == ScreenshotScope.CursorMonitor && vmSettings.Current.Recording.StorageReserveMb == 2048, vm.SaveStatusMessage);
        vm.ResetDefaultsCommand.Execute(null);
        Check("VM-02 reset defaults restores draft options", vm.DraftFrameRate == 30 && vm.DraftBitrateMbps == 12 && vm.DraftScreenshotScope == ScreenshotScope.PrimaryMonitor && vm.DraftStorageReserveMb == 512);
        vm.ToggleCapture(HotkeyAction.Screenshot);
        bool handled = vm.HandleCaptureKey(Key.F10, ModifierKeys.Control);
        Check("VM-03 hotkey capture updates draft", handled && vm.ScreenshotHotkey.Gesture.Key == Key.F10 && vm.ScreenshotHotkey.Gesture.Modifiers == ModifierKeys.Control && vm.ScreenshotHotkey.Error == null);
        vm.ToggleCapture(HotkeyAction.ToggleRecording);
        vm.HandleCaptureKey(Key.F10, ModifierKeys.Control);
        Check("VM-04 conflicting capture sets error", vm.ToggleRecordingHotkey.HasError);
        vm.Dispose();

        // ---------- mp4 inspector synthetic
        string mp4Dir = Path.Combine(workDir, "mp4");
        Directory.CreateDirectory(mp4Dir);
        string full = Path.Combine(mp4Dir, "full.mp4");
        File.WriteAllBytes(full, BuildSyntheticMp4(true));
        var ins = Mp4Inspector.Inspect(full);
        Check("MP4-01 H264+AAC accepted", ins.IsValid && ins.Width == 1920 && ins.Height == 1080 && ins.VideoCodecs.Contains("H.264") && ins.AudioCodecs.Contains("AAC"), ins.ErrorMessage ?? $"{ins.Width}x{ins.Height}");
        string mute = Path.Combine(mp4Dir, "mute.mp4");
        File.WriteAllBytes(mute, BuildSyntheticMp4(false));
        var insMuteStrict = Mp4Inspector.Inspect(mute, requireAudio: true);
        var insMuteLoose = Mp4Inspector.Inspect(mute, requireAudio: false);
        Check("MP4-02 silent recording only accepted when audio not requested", !insMuteStrict.IsValid && insMuteLoose.IsValid && insMuteLoose.AudioCodecs.Count == 0, insMuteStrict.ErrorMessage ?? "");
        string truncated = Path.Combine(mp4Dir, "truncated.mp4");
        byte[] complete = BuildSyntheticMp4(true);
        File.WriteAllBytes(truncated, complete.Take(complete.Length - 100).ToArray());
        Check("MP4-03 truncation rejected", !Mp4Inspector.Inspect(truncated).IsValid);
        string notMp4 = Path.Combine(mp4Dir, "random.bin");
        File.WriteAllBytes(notMp4, new byte[2048]);
        Check("MP4-04 garbage rejected", !Mp4Inspector.Inspect(notMp4).IsValid);


        // ================= V2.1 =================
        // ---------- region math & crop
        {
            CaptureRegion drag = CaptureRegion.FromPoints(120, 80, 20, 10);
            Check("REG-01 drag normalized", drag == new CaptureRegion(20, 10, 100, 70));
            Check("REG-02 clamp pixel", CaptureRegion.ClampPixel(-5, 100) == 0 && CaptureRegion.ClampPixel(150, 100) == 100 && CaptureRegion.ClampPixel(33.6, 100) == 34);
            CaptureRegion inter = new CaptureRegion(-10, -10, 50, 40).IntersectWith(0, 0, 30, 30);
            Check("REG-03 intersect clamp", inter == new CaptureRegion(0, 0, 30, 30));
            CapturedScreen pattern = CreatePatternFrame(64, 48);
            CapturedScreen cropped = ScreenshotService.CropFrame(pattern, new CaptureRegion(5, 4, 20, 10));
            bool identical = cropped.Width == 20 && cropped.Height == 10 && cropped.Stride == 80 && cropped.BgraPixels.Length == 800;
            if (identical)
            {
                for (int y = 0; y < 10 && identical; y++)
                {
                    for (int xb = 0; xb < 80; xb++)
                    {
                        if (cropped.BgraPixels[y * 80 + xb] != pattern.BgraPixels[(4 + y) * pattern.Stride + 5 * 4 + xb])
                        {
                            identical = false;
                            break;
                        }
                    }
                }
            }
            Check("REG-04 crop pixels and stride", identical);
            bool outsideThrew = false;
            try { ScreenshotService.CropFrame(pattern, new CaptureRegion(100, 100, 10, 10)); } catch (ScreenshotException) { outsideThrew = true; }
            Check("REG-05 crop outside throws", outsideThrew);
            CapturedScreen clampedCrop = ScreenshotService.CropFrame(pattern, new CaptureRegion(60, 44, 10, 10));
            Check("REG-06 crop clamps to bounds", clampedCrop.Width == 4 && clampedCrop.Height == 4 && clampedCrop.Stride == 16);
        }
        // ---------- region screenshot pipeline with fake selector
        {
            CapturedScreen pattern = CreatePatternFrame(64, 48);
            var fakeRegion = new FakeRegionService { Next = new RegionSelection(pattern, new CaptureRegion(7, 5, 23, 13), new CaptureRegion(107, 55, 23, 13)) };
            using var regionShot = new ScreenshotService(new FakeCaptureSource(), shotSettings, rules, null, fakeRegion);
            ScreenshotResult rr = regionShot.CaptureRegionInteractiveAsync().GetAwaiter().GetResult();
            Check("SHOT-06 region screenshot uses selection pixels", rr != null && rr.PixelWidth == 23 && rr.PixelHeight == 13 && fakeRegion.LastPurpose == RegionSelectionPurpose.Screenshot, rr?.FilePath ?? "null");
            if (rr != null)
            {
                byte[] png = File.ReadAllBytes(rr.FilePath!);
                uint pw = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4));
                uint ph = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4));
                Check("SHOT-07 region PNG header matches", pw == 23 && ph == 13 && rr.FileSizeBytes == png.Length);
            }
            fakeRegion.Next = null;
            string photosDir = Path.Combine(shotRoot, "Photos");
            int before = Directory.Exists(photosDir) ? Directory.GetFiles(photosDir, "*.png").Length : 0;
            ScreenshotResult cancelled = regionShot.CaptureRegionInteractiveAsync().GetAwaiter().GetResult();
            int after = Directory.Exists(photosDir) ? Directory.GetFiles(photosDir, "*.png").Length : 0;
            Check("SHOT-08 cancel returns null without new file", cancelled == null && before == after);
            var regionPhysical = new RegionSelection(pattern, new CaptureRegion(7, 5, 23, 13), new CaptureRegion(107, 55, 23, 13));
            Check("SHOT-09 selection carries physical screen region", regionPhysical.PhysicalRegion == new CaptureRegion(107, 55, 23, 13));
        }
        // ---------- L+A chord model / validation / tracker
        {
            HotkeyGesture rec = HotkeySettings.Default.ToggleRecording;
            Check("HK-07 default recording is L+A", rec.IsChord && rec.Prefix == Key.L && rec.Key == Key.A && rec.Modifiers == ModifierKeys.None && rec.DisplayText == "L+A", rec.DisplayText);
            HotkeySettings chordSettings = HotkeySettings.Default;
            Check("HK-08 L+A settings valid", validator.Validate(chordSettings).IsValid);
            var badMods = new HotkeySettings(chordSettings.Screenshot, new HotkeyGesture(Key.A, ModifierKeys.Control, Key.L), chordSettings.TogglePause);
            Check("HK-09 chord rejects extra modifiers", !validator.Validate(badMods).IsValid);
            var sameKeys = new HotkeySettings(chordSettings.Screenshot, new HotkeyGesture(Key.L, ModifierKeys.None, Key.L), chordSettings.TogglePause);
            Check("HK-10 chord rejects same keys", !validator.Validate(sameKeys).IsValid);
            var dupChord = new HotkeySettings(chordSettings.ToggleRecording, chordSettings.ToggleRecording, chordSettings.TogglePause);
            Check("HK-11 duplicate chord detected", !validator.Validate(dupChord).IsValid);
            var chords = new Dictionary<HotkeyAction, HotkeyGesture> { [HotkeyAction.ToggleRecording] = rec };
            var tracker = new ChordGestureTracker();
            int vkL = KeyInterop.VirtualKeyFromKey(Key.L), vkA = KeyInterop.VirtualKeyFromKey(Key.A), vkX = KeyInterop.VirtualKeyFromKey(Key.X);
            Check("CH-01 L alone does not trigger", tracker.ProcessKeyDown(vkL, chords) == null);
            Check("CH-02 L then A triggers", tracker.ProcessKeyDown(vkA, chords) == HotkeyAction.ToggleRecording);
            Check("CH-03 auto-repeat does not retrigger", tracker.ProcessKeyDown(vkA, chords) == null);
            tracker.ProcessKeyUp(vkA);
            Check("CH-04 pressing A again while L held triggers", tracker.ProcessKeyDown(vkA, chords) == HotkeyAction.ToggleRecording);
            tracker.ProcessKeyUp(vkL); tracker.ProcessKeyUp(vkA);
            Check("CH-05 after release no trigger", tracker.ProcessKeyDown(vkX, chords) == null && tracker.ProcessKeyDown(vkA, chords) == null);
            tracker.Reset();
            Check("CH-06 reverse order A then L triggers", tracker.ProcessKeyDown(vkA, chords) == null && tracker.ProcessKeyDown(vkL, chords) == HotkeyAction.ToggleRecording);
            tracker.Reset();
            Check("CH-07 unrelated X+other does not trigger", tracker.ProcessKeyDown(vkX, chords) == null && tracker.ProcessKeyDown(vkA, chords) == null);
            tracker.Reset();
            var plain = new Dictionary<HotkeyAction, HotkeyGesture> { [HotkeyAction.ToggleRecording] = new HotkeyGesture(Key.F12, ModifierKeys.None) };
            Check("CH-08 tracker ignores non-chord gestures", tracker.ProcessKeyDown(KeyInterop.VirtualKeyFromKey(Key.F12), plain) == null);
        }
        // ---------- settings migration to L+A
        {
            string migDir = Path.Combine(workDir, "migrate");
            Directory.CreateDirectory(migDir);
            string p1 = Path.Combine(migDir, "old-default.json");
            string oldDefaultJson = "{\n \"Hotkeys\": {\n  \"Screenshot\": {\"Key\": " + (int)Key.F10 + ", \"Modifiers\": 0},\n  \"ToggleRecording\": {\"Key\": " + (int)Key.F12 + ", \"Modifiers\": 0},\n  \"TogglePause\": {\"Key\": " + (int)Key.Space + ", \"Modifiers\": 0}\n },\n \"MediaRootPath\": " + JsonSerializer.Serialize(media) + "\n}";
            File.WriteAllText(p1, oldDefaultJson);
            var migSvc = new JsonSettingsService(p1, validator, rules);
            Check("MIG-01 old F12 default upgraded to L+A", migSvc.RecoveryWarning == null && migSvc.Current.Hotkeys.ToggleRecording == HotkeySettings.Default.ToggleRecording && migSvc.Current.SettingsVersion == AppSettings.CurrentSettingsVersion, migSvc.RecoveryWarning ?? migSvc.Current.Hotkeys.ToggleRecording.DisplayText);
            string p2 = Path.Combine(migDir, "old-custom.json");
            string customJson = "{\n \"Hotkeys\": {\n  \"Screenshot\": {\"Key\": " + (int)Key.F10 + ", \"Modifiers\": 0},\n  \"ToggleRecording\": {\"Key\": " + (int)Key.F9 + ", \"Modifiers\": 0},\n  \"TogglePause\": {\"Key\": " + (int)Key.Space + ", \"Modifiers\": 0}\n },\n \"MediaRootPath\": " + JsonSerializer.Serialize(media) + "\n}";
            File.WriteAllText(p2, customJson);
            var customSvc = new JsonSettingsService(p2, validator, rules);
            Check("MIG-02 custom old recording key preserved", customSvc.Current.Hotkeys.ToggleRecording.Key == Key.F9 && customSvc.Current.Hotkeys.ToggleRecording.Prefix == Key.None && customSvc.Current.SettingsVersion == AppSettings.CurrentSettingsVersion);
            string chordOldJson = JsonSerializer.Serialize(new { Hotkeys = new { Screenshot = new { Key = Key.F10, Modifiers = 0 }, ToggleRecording = new { Key = Key.A, Modifiers = 0, Prefix = Key.L }, TogglePause = new { Key = Key.Space, Modifiers = 0 } }, MediaRootPath = media });
            string p3 = Path.Combine(migDir, "chord.json");
            File.WriteAllText(p3, chordOldJson);
            var chordReload = new JsonSettingsService(p3, validator, rules);
            Check("MIG-03 chord L+A persists across reload", chordReload.RecoveryWarning == null && chordReload.Current.Hotkeys.ToggleRecording.IsChord && chordReload.Current.Hotkeys.ToggleRecording.Prefix == Key.L && chordReload.Current.Hotkeys.ToggleRecording.Key == Key.A, chordReload.RecoveryWarning ?? "");
        }
        // ---------- settings VM default shows L+A
        {
            string vm2Path = Path.Combine(workDir, "vm2-settings.json");
            var vmSettings2 = new JsonSettingsService(vm2Path, validator, rules);
            using var vm2 = new SettingsViewModel(vmSettings2, validator, rules, new FakeFolderPicker());
            Check("VM-05 settings shows L+A default", vm2.ToggleRecordingHotkey.GestureText == "L+A" && vm2.ToggleRecordingHotkey.Gesture == HotkeySettings.Default.ToggleRecording, vm2.ToggleRecordingHotkey.GestureText);
        }
        // ---------- ViewModel routing: L+A idle -> region selection -> StartRegionAsync; cancel does not start
        {
            string vm3Path = Path.Combine(workDir, "vm3-settings.json");
            var vm3Settings = new JsonSettingsService(vm3Path, validator, rules);
            var fakeRec = new IdleRecordingService();
            var fakeShot = new NullScreenshotService();
            var fakeRegion = new FakeRegionService();
            using var vm3 = new MainViewModel(fakeRec, fakeShot, vm3Settings, new NullDialog(), new WpfUiDispatcher(Dispatcher.CurrentDispatcher), fakeRegion);

            // 1) 空闲按录屏热键 -> 调用框选；用户取消（null）不应调用录制服务
            fakeRegion.Next = null;
            vm3.HandleGlobalHotkey(HotkeyAction.ToggleRecording);
            Pump(120);
            Check("VM-06 hotkey idle asks region selection", fakeRegion.Calls == 1 && fakeRegion.LastPurpose == RegionSelectionPurpose.Recording && fakeRec.StartCalls == 0 && vm3.NoticeMessage.Contains("取消"), $"calls={fakeRegion.Calls} starts={fakeRec.StartCalls} notice={vm3.NoticeMessage}");

            // 2) 通过命令框选录屏：选区物理坐标传给录制服务
            var frame = CreatePatternFrame(64, 48);
            var expectedPhysical = new CaptureRegion(340, 290, 520, 310);
            fakeRegion.Next = new RegionSelection(frame, new CaptureRegion(10, 10, 20, 20), expectedPhysical);
            vm3.RegionRecordingCommand.ExecuteAsync().GetAwaiter().GetResult();
            Check("VM-07 selected physical region forwarded to recording", fakeRec.StartCalls == 1 && fakeRec.StartedRegion == expectedPhysical, fakeRec.StartedRegion?.ToString() ?? "null");

            // 3) 没有框选服务时命令不可用
            using var vmNoRegion = new MainViewModel(new IdleRecordingService(), fakeShot, vm3Settings, new NullDialog(), new WpfUiDispatcher(Dispatcher.CurrentDispatcher), null);
            Check("VM-08 region commands disabled without region service", !vmNoRegion.RegionRecordingCommand.CanExecute(null));
        }

        Console.WriteLine();
        Console.WriteLine($"===== {_passed} passed, {Failures.Count} failed =====");
        foreach (string f in Failures) Console.WriteLine("  FAILED: " + f);
        return Failures.Count == 0 ? 0 : 1;
    }

    private static Box MakeBox(string type, byte[] payload)
    {
        byte[] result = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(0, 4), (uint)result.Length);
        Encoding.ASCII.GetBytes(type, result.AsSpan(4, 4));
        payload.CopyTo(result.AsSpan(8));
        return new Box(result);
    }

    private readonly record struct Box(byte[] Bytes);

    private static byte[] BuildSyntheticMp4(bool withAudio)
    {
        byte[] sampleEntry(string codec, ushort width, ushort height, int payloadSize)
        {
            byte[] p = new byte[payloadSize];
            // 显式写入 avc1 样本条目的宽高字段（入口起始 +32 / +34）
            BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(24, 2), width);
            BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(26, 2), height);
            return MakeBox(codec, p).Bytes;
        }
        var entries = new List<byte>();
        entries.AddRange(sampleEntry("avc1", 1920, 1080, 78));
        if (withAudio) entries.AddRange(sampleEntry("mp4a", 0, 0, 40));
        byte[] stsdPayload = new byte[8 + entries.Count];
        BinaryPrimitives.WriteUInt32BigEndian(stsdPayload.AsSpan(4, 4), (uint)(withAudio ? 2 : 1));
        entries.CopyTo(stsdPayload, 8);
        Box stsd = MakeBox("stsd", stsdPayload);
        Box stbl = MakeBox("stbl", stsd.Bytes);
        Box minf = MakeBox("minf", stbl.Bytes);
        Box mdia = MakeBox("mdia", minf.Bytes);
        Box trak = MakeBox("trak", mdia.Bytes);
        Box moov = MakeBox("moov", trak.Bytes);
        byte[] ftypPayload = Encoding.ASCII.GetBytes("isom\0\0\0\0isomiso2");
        Box ftyp = MakeBox("ftyp", ftypPayload);
        Box mdat = MakeBox("mdat", new byte[4096]);
        using MemoryStream ms = new MemoryStream();
        ms.Write(ftyp.Bytes);
        ms.Write(mdat.Bytes);
        ms.Write(moov.Bytes);
        return ms.ToArray();
    }

    // ------------------------------------------------------------------ fakes
    private sealed class FakeCaptureSource : IScreenCaptureSource
    {
        public int Calls { get; private set; }
        public ScreenshotSettings LastOptions { get; private set; }
        private static readonly byte[] Pixels = Enumerable.Range(0, 64 * 48 * 4).Select(i => (byte)(i % 251)).ToArray();

        public Task<CapturedScreen> CapturePrimaryAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new CapturedScreen(64, 48, 64 * 4, Pixels));

        public Task<CapturedScreen> CaptureAsync(ScreenshotSettings options, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastOptions = options;
            return Task.FromResult(new CapturedScreen(64, 48, 64 * 4, Pixels));
        }
    }

    private sealed class ThrowingCaptureSource : IScreenCaptureSource
    {
        public Task<CapturedScreen> CapturePrimaryAsync(CancellationToken cancellationToken = default) => throw new InvalidOperationException("模拟采集设备异常");
    }

    private sealed class FakeFolderPicker : IFolderPickerService
    {
        public string PickFolder(string initialDirectory) => null;
    }

    private sealed class FakeRegionService : IRegionCaptureService
    {
        public RegionSelection Next { get; set; }
        public RegionSelectionPurpose LastPurpose { get; private set; }
        public int Calls { get; private set; }
        public Task<RegionSelection> SelectAsync(RegionSelectionPurpose purpose, bool includeCursor, CancellationToken cancellationToken = default)
        {
            LastPurpose = purpose;
            Calls++;
            return Task.FromResult(Next);
        }
    }

    private static CapturedScreen CreatePatternFrame(int width, int height)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int o = y * stride + x * 4;
                pixels[o] = (byte)x;
                pixels[o + 1] = (byte)y;
                pixels[o + 2] = (byte)(x * 3 + y * 5);
                pixels[o + 3] = 255;
            }
        }
        return new CapturedScreen(width, height, stride, pixels);
    }

    // ------------------------------------------------------------------ snapshots
    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void RenderWindow(Window window, string file)
    {
        window.UpdateLayout();
        Pump(260);
        window.UpdateLayout();
        Pump(80);
        int w = (int)Math.Ceiling(window.ActualWidth);
        int h = (int)Math.Ceiling(window.ActualHeight);
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using FileStream fs = File.Create(file);
        encoder.Save(fs);
        Console.WriteLine($"SNAPSHOT {file} {w}x{h}");
    }

    private static int RunSnapshots(string workDir)
    {
        Console.WriteLine("wpf snapshot run");
        string profile = Path.Combine(workDir, "profile");
        string root = Path.Combine(workDir, "media");
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(root);
        Environment.SetEnvironmentVariable("CAPTUREHUB_SETTINGS_PATH", Path.Combine(profile, "settings.json"));
        Environment.SetEnvironmentVariable("CAPTUREHUB_MEDIA_ROOT", root);

        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var dict = (ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/CaptureHubPro;component/Themes/Styles.xaml", UriKind.Relative));
        app.Resources.MergedDictionaries.Add(dict);

        var validator = new HotkeyValidationService();
        var rules = new DirectoryRuleService();
        var settings = new JsonSettingsService(null, validator, rules);
        var recording = new RealRecordingService(settings, rules);
        var regionService = new ScreenRegionService();
        var screenshot = new ScreenshotService(new WgcDesktopCapture(), settings, rules, null, regionService);
        var dialog = new NullDialog();
        var vm = new MainViewModel(recording, screenshot, settings, dialog, new WpfUiDispatcher(Dispatcher.CurrentDispatcher), regionService);
        vm.ShowExternalNotice("示例：录屏已保存 · Recording_20261228_193000.mp4 · 00:00:12 · H.264 + AAC · 30 FPS · 2560×1600", NoticeKind.Success);
        var main = new MainWindow(vm) { ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000 };
        main.Show();
        RenderWindow(main, Path.Combine(workDir, "01-main-window.png"));
        main.AllowClose = true;
        main.Close();

        var settings2 = new JsonSettingsService(null, validator, rules);
        // Preserve the showcase of V2 options in the settings window snapshot without changing the user's real profile.
        settings2.SaveAsync(settings2.Current with
        {
            Recording = new RecordingSettings { FrameRate = 60, BitrateMbps = 20, StorageReserveMb = 1024, CaptureSystemAudio = true, CaptureMicrophone = true, CaptureCursor = true, PreferHardwareEncoding = true },
            Screenshot = new ScreenshotSettings { Scope = ScreenshotScope.AllMonitors, CaptureCursor = true }
        }).GetAwaiter().GetResult();
        var svm = new SettingsViewModel(settings2, validator, rules, new FakeFolderPicker());
        var settingsWindow = new SettingsWindow(svm) { ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000 };
        settingsWindow.Show();
        RenderWindow(settingsWindow, Path.Combine(workDir, "02-settings-record.png"));
        settingsWindow.Close();
        screenshot.Dispose();
        recording.Dispose();
        Console.WriteLine("snapshots done");
        return 0;
    }

    private sealed class NullDialog : IDialogService
    {
        public bool? ShowSettings() => null;
    }

    // ------------------------------------------------------------------ real smoke tests
    private static async Task<int> RunSmoke(string workDir)
    {
        string profile = Path.Combine(workDir, "profile");
        string root = Path.Combine(workDir, "media");
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(root);
        Environment.SetEnvironmentVariable("CAPTUREHUB_SETTINGS_PATH", Path.Combine(profile, "settings.json"));
        Environment.SetEnvironmentVariable("CAPTUREHUB_MEDIA_ROOT", root);
        var validator = new HotkeyValidationService();
        var rules = new DirectoryRuleService();
        var settings = new JsonSettingsService(null, validator, rules);
        settings.SaveAsync(new AppSettings(HotkeySettings.Default, root)).GetAwaiter().GetResult();
        Console.WriteLine("OS: " + Environment.OSVersion + " | 64bit: " + Environment.Is64BitProcess);
        Console.WriteLine("free bytes: " + StorageSpace.GetAvailableFreeBytes(root));

        // 1) real desktop capture via WGC
        var wgc = new WgcDesktopCapture(TimeSpan.FromSeconds(6));
        foreach (ScreenshotScope scope in new[] { ScreenshotScope.PrimaryMonitor, ScreenshotScope.CursorMonitor, ScreenshotScope.AllMonitors })
        {
            var sw = Stopwatch.StartNew();
            try
            {
                CapturedScreen frame = await wgc.CaptureAsync(new ScreenshotSettings { Scope = scope, CaptureCursor = true }, CancellationToken.None);
                long nonZero = frame.BgraPixels.LongLength - frame.BgraPixels.Count(b => b == 0);
                Console.WriteLine($"WGC {scope}: OK {frame.Width}x{frame.Height} stride={frame.Stride} bytes={frame.BgraPixels.LongLength} in {sw.ElapsedMilliseconds}ms; nonBlackBytes={nonZero}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"WGC {scope}: FAILED after {sw.ElapsedMilliseconds}ms: {ex.GetType().Name}: {ex.Message}");
            }
        }

        // 1b) capture through ScreenshotService and verify on-disk PNG
        using (var shot = new ScreenshotService(new WgcDesktopCapture(TimeSpan.FromSeconds(6)), settings, rules))
        {
            try
            {
                ScreenshotResult result = await shot.CaptureAsync();
                byte[] head = File.ReadAllBytes(result.FilePath!).Take(32).ToArray();
                uint w = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(16, 4));
                uint h = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(20, 4));
                Console.WriteLine($"SCREENSHOT OK: {result.FilePath} bytes={result.FileSizeBytes} reported={result.PixelWidth}x{result.PixelHeight} pngIHDR={w}x{h}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"SCREENSHOT FAILED: {ex.GetType().Name}: {ex.Message}");
            }
        }

        // 2) real recording attempt (with default audio)
        await TryRecord(workDir, settings, rules, "default", settings.Current.Recording);
        // 3) silent recording attempt isolates audio-device issues
        var silent = settings.Current.Recording with { CaptureSystemAudio = false, CaptureMicrophone = false, PreferHardwareEncoding = false };
        try
        {
            AppSettings updated = settings.Current with { Recording = silent };
            await settings.SaveAsync(updated);
            await TryRecord(workDir, settings, rules, "silent-software", silent);
        }
        catch (Exception ex)
        {
            Console.WriteLine("SMOKE setup error: " + ex.Message);
        }
        return 0;
    }

    private static async Task TryRecord(string workDir, JsonSettingsService settings, DirectoryRuleService rules, string label, RecordingSettings options)
    {
        Console.WriteLine($"--- recording attempt [{label}] {options.Summary} ---");
        var service = new RealRecordingService(settings, rules);
        service.NoticeRequested += (_, msg) => Console.WriteLine("NOTICE: " + msg);
        service.SnapshotChanged += (_, snap) => Console.WriteLine($"  snapshot {snap.State} elapsed={snap.Elapsed:mm\\:ss\\.ff} err={snap.ErrorMessage}");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var sw = Stopwatch.StartNew();
            await service.StartAsync(cts.Token);
            Console.WriteLine($"StartAsync returned state={service.Snapshot.State} in {sw.ElapsedMilliseconds}ms");
            if (service.Snapshot.State == RecordingState.Recording)
            {
                await Task.Delay(3000);
                await service.PauseAsync();
                Console.WriteLine("Paused at " + service.Snapshot.Elapsed);
                await Task.Delay(800);
                await service.ResumeAsync();
                await Task.Delay(3000);
                RecordingResult result = await service.StopAsync();
                Console.WriteLine($"RESULT: file={result.FilePath} size={result.FileSizeBytes} duration={result.EffectiveDuration} codecs={result.CodecSummary}");
            }
            else
            {
                Console.WriteLine("RECORDING DID NOT START: " + service.Snapshot.ErrorMessage);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"RECORDING EXCEPTION: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            service.Dispose();
        }
    }
    // ------------------------------------------------------------------ V2.1 real interaction tests
    private sealed class IdleRecordingService : IRecordingService
    {
        public RecordingSnapshot Snapshot => RecordingSnapshot.Idle;
#pragma warning disable CS0067
        public event EventHandler<RecordingSnapshot> SnapshotChanged;
#pragma warning restore CS0067
        public CaptureRegion? StartedRegion { get; private set; }
        public int StartCalls { get; private set; }
        public Task StartAsync(CancellationToken cancellationToken = default) { StartCalls++; return Task.CompletedTask; }
        public Task StartRegionAsync(CaptureRegion physicalRegion, CancellationToken cancellationToken = default) { StartedRegion = physicalRegion; StartCalls++; return Task.CompletedTask; }
        public Task PauseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ResumeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<RecordingResult> StopAsync(CancellationToken cancellationToken = default) => Task.FromResult(new RecordingResult("none", TimeSpan.Zero));
        public Task FailAsync(string reason, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ResetAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
    }

    private sealed class NullScreenshotService : IScreenshotService
    {
        public Task<ScreenshotResult> CaptureAsync(CancellationToken cancellationToken = default) => Task.FromResult(new ScreenshotResult("none.png", DateTimeOffset.Now));
    }

    private static void Keybd(byte virtualKey, bool keyUp)
    {
        keybd_event(virtualKey, 0, keyUp ? 0x0002u : 0u, UIntPtr.Zero);
    }

    private static int RunHotkeyE2E(string workDir)
    {
        string profile = Path.Combine(workDir, "hotkey-profile");
        string root = Path.Combine(workDir, "hotkey-media");
        string appRoot = Path.Combine(workDir, "hotkey-app");
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(appRoot);
        var validator = new HotkeyValidationService();
        var rules = new DirectoryRuleService(appRoot);
        var settings = new JsonSettingsService(Path.Combine(profile, "settings.json"), validator, rules);
        settings.SaveAsync(new AppSettings(HotkeySettings.Default, root) { SettingsVersion = AppSettings.CurrentSettingsVersion }).GetAwaiter().GetResult();

        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var dispatcher = Dispatcher.CurrentDispatcher;
        var recording = new IdleRecordingService();
        int triggered = 0;
        var events = new List<string>();
        using var hotkey = new GlobalHotkeyService(settings, recording, dispatcher);
        hotkey.HotkeyPressed += (_, action) =>
        {
            events.Add(action.ToString());
            if (action == HotkeyAction.ToggleRecording) Interlocked.Increment(ref triggered);
            Console.WriteLine("HOTKEY EVENT " + action);
        };
        hotkey.RegistrationIssue += (_, message) => Console.WriteLine("REG ISSUE " + message);
        hotkey.Start();
        Console.WriteLine($"hookInstalled={hotkey.IsChordHookInstalled} chordActive={hotkey.IsChordActive(HotkeyAction.ToggleRecording)} screenshotRegistered={hotkey.IsRegistered(HotkeyAction.Screenshot)} recordingKey={settings.Current.Hotkeys.ToggleRecording.DisplayText}");

        // 自己的小窗口接收注入按键，避免键入到用户前台程序。
        var win = new Window { Title = "CaptureHub Pro hotkey self-test", Width = 360, Height = 180, Left = 60, Top = 60, Topmost = true, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
        win.Show();
        win.Activate();
        Pump(350);

        byte vkL = (byte)KeyInterop.VirtualKeyFromKey(Key.L);
        byte vkA = (byte)KeyInterop.VirtualKeyFromKey(Key.A);

        // 只按 L：不应触发
        Keybd(vkL, false); Pump(80); Keybd(vkL, true); Pump(180);
        Console.WriteLine($"after L alone: triggered={triggered}");
        int afterL = triggered;

        // L 按住 + A：应触发一次
        Keybd(vkL, false); Pump(90); Keybd(vkA, false); Pump(200); Keybd(vkA, true); Pump(60); Keybd(vkL, true); Pump(220);
        Console.WriteLine($"after L+A #1: triggered={triggered}");
        int afterFirst = triggered;

        // 第二次组合：应再触发一次
        Keybd(vkL, false); Pump(70); Keybd(vkA, false); Pump(160); Keybd(vkA, true); Pump(60); Keybd(vkL, true); Pump(220);
        Console.WriteLine($"after L+A #2: triggered={triggered}");
        int afterSecond = triggered;

        // 只按 A：不应触发
        Keybd(vkA, false); Pump(80); Keybd(vkA, true); Pump(200);
        Console.WriteLine($"after A alone: triggered={triggered}");
        bool ok = hotkey.IsChordHookInstalled && hotkey.IsChordActive(HotkeyAction.ToggleRecording) && afterL == 0 && afterFirst == 1 && afterSecond == 2 && triggered == 2;
        Win32CloseWindow(win);
        // 不阻塞等待窗口，直接关闭调度器。
        dispatcher.InvokeShutdown();
        hotkey.Dispose();
        Console.WriteLine(ok ? "HOTKEY E2E PASS" : "HOTKEY E2E FAIL");
        return ok ? 0 : 1;
    }

    private static void Win32CloseWindow(Window window)
    {
        try
        {
            if (window.IsLoaded) window.Close();
        }
        catch
        {
        }
    }

    private static void SendMouseDrag(int startX, int startY, int endX, int endY)
    {
        SetCursorPos(startX, startY);
        Thread.Sleep(120);
        mouse_event(0x0002u, 0, 0, 0, UIntPtr.Zero); // left down
        Thread.Sleep(80);
        const int steps = 24;
        for (int i = 1; i <= steps; i++)
        {
            int x = startX + (endX - startX) * i / steps;
            int y = startY + (endY - startY) * i / steps;
            SetCursorPos(x, y);
            Thread.Sleep(18);
        }
        Thread.Sleep(160);
        mouse_event(0x0004u, 0, 0, 0, UIntPtr.Zero); // left up
    }

    private static async Task<int> RunRegionE2E(string workDir)
    {
        string root = Path.Combine(workDir, "region-media");
        string appRoot = Path.Combine(workDir, "region-app");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(appRoot);
        var validator = new HotkeyValidationService();
        var rules = new DirectoryRuleService(appRoot);
        var settings = new JsonSettingsService(Path.Combine(workDir, "region-settings.json"), validator, rules);
        settings.SaveAsync(new AppSettings(HotkeySettings.Default, root) { SettingsVersion = AppSettings.CurrentSettingsVersion }).GetAwaiter().GetResult();

        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var dispatcher = Dispatcher.CurrentDispatcher;
        bool allOk = true;

        // 真实鼠标拖拽框选截图
        int sx = 300, sy = 250, dragEndX = 900, dragEndY = 700;
        Console.WriteLine($"--- region screenshot drag ({sx},{sy}) -> ({dragEndX},{dragEndY}) ---");
        using (var shot = new ScreenshotService(new WgcDesktopCapture(), settings, rules, null, new ScreenRegionService()))
        {
            Task<ScreenshotResult?> shotTask = shot.CaptureRegionInteractiveAsync();
            var injector = Task.Run(async () =>
            {
                for (int i = 0; i < 150; i++)
                {
                    await Task.Delay(100);
                    bool visible = dispatcher.Invoke(() => app.Windows.OfType<SelectionOverlayWindow>().Any(w => w.IsLoaded));
                    if (visible) break;
                }
                await Task.Delay(350);
                Console.WriteLine("injecting mouse drag into overlay");
                SendMouseDrag(sx, sy, dragEndX, dragEndY);
            });
            while (!shotTask.IsCompleted) Pump(50);
            ScreenshotResult rr = await shotTask;
            await injector;
            bool ok = false;
            if (rr != null)
            {
                byte[] png = File.ReadAllBytes(rr.FilePath!);
                uint pw = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4));
                uint ph = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4));
                int expectedW = dragEndX - sx, expectedH = dragEndY - sy;
                ok = Math.Abs(rr.PixelWidth - expectedW) <= 2 && Math.Abs(rr.PixelHeight - expectedH) <= 2 && pw == rr.PixelWidth && ph == rr.PixelHeight;
                Console.WriteLine($"REGION SCREENSHOT RESULT: {rr.FilePath} size={rr.FileSizeBytes} pixels={rr.PixelWidth}x{rr.PixelHeight} expected={expectedW}x{expectedH} IHDR={pw}x{ph} ok={ok}");
            }
            else
            {
                Console.WriteLine("REGION SCREENSHOT RESULT: null (unexpected cancel)");
            }
            allOk &= ok;
            Pump(200);

            // Esc 取消框选
            Task<ScreenshotResult?> cancelTask = shot.CaptureRegionInteractiveAsync();
            var escInjector = Task.Run(async () =>
            {
                for (int i = 0; i < 150; i++)
                {
                    await Task.Delay(100);
                    bool visible = dispatcher.Invoke(() => app.Windows.OfType<SelectionOverlayWindow>().Any(w => w.IsLoaded));
                    if (visible) break;
                }
                await Task.Delay(300);
                Keybd(0x1B, false);
                Thread.Sleep(70);
                Keybd(0x1B, true);
            });
            while (!cancelTask.IsCompleted) Pump(50);
            ScreenshotResult cancelResult = await cancelTask;
            await escInjector;
            bool cancelOk = cancelResult == null;
            Console.WriteLine($"REGION CANCEL RESULT: {(cancelResult == null ? "null as expected" : "unexpected " + cancelResult.FilePath)} ok={cancelOk}");
            allOk &= cancelOk;
        }

        // 真实区域录屏（原生 SourceRect 裁剪）
        Console.WriteLine("--- region recording 640x360 at (300,250) ---");
        using (var recording = new RealRecordingService(settings, rules))
        {
            recording.SnapshotChanged += (_, snap) => Console.WriteLine($"  snapshot {snap.State} {snap.Elapsed:mm\\:ss\\.ff} {snap.ErrorMessage}");
            var region = new CaptureRegion(300, 250, 640, 360);
            try
            {
                await recording.StartRegionAsync(region, CancellationToken.None);
                Console.WriteLine("StartRegionAsync state=" + recording.Snapshot.State);
                if (recording.Snapshot.State == RecordingState.Recording)
                {
                    await Task.Delay(2500);
                    await recording.PauseAsync();
                    Console.WriteLine("paused at " + recording.Snapshot.Elapsed);
                    await Task.Delay(500);
                    await recording.ResumeAsync();
                    await Task.Delay(2500);
                    RecordingResult result = await recording.StopAsync();
                    Mp4Inspection inspection = Mp4Inspector.Inspect(result.FilePath!, true);
                    bool regionOk = result.FileSizeBytes > 0 && inspection.IsValid && inspection.Width == 640 && inspection.Height == 360;
                    Console.WriteLine($"REGION RECORD RESULT: file={result.FilePath} bytes={result.FileSizeBytes} duration={result.EffectiveDuration} summary={result.CodecSummary} inspected={inspection.Width}x{inspection.Height} valid={inspection.IsValid} err={inspection.ErrorMessage} ok={regionOk}");
                    allOk &= regionOk;
                }
                else
                {
                    Console.WriteLine("REGION RECORD FAILED: " + recording.Snapshot.ErrorMessage);
                    allOk = false;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("REGION RECORD EXCEPTION: " + ex);
                allOk = false;
            }
        }

        // 选区跨越/超出显示器应给出明确错误
        using (var bad = new RealRecordingService(settings, rules))
        {
            try
            {
                await bad.StartRegionAsync(new CaptureRegion(100000, 100000, 200, 200), CancellationToken.None);
                bool failedGracefully = bad.Snapshot.State == RecordingState.Failed && (bad.Snapshot.ErrorMessage ?? "").Contains("显示器");
                Console.WriteLine($"INVALID REGION: state={bad.Snapshot.State} msg={bad.Snapshot.ErrorMessage} ok={failedGracefully}");
                allOk &= failedGracefully;
            }
            catch (RecordingException ex)
            {
                Console.WriteLine("INVALID REGION threw RecordingException: " + ex.Message);
            }
        }

        Console.WriteLine(allOk ? "REGION E2E PASS" : "REGION E2E FAIL");
        return allOk ? 0 : 1;
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

}
