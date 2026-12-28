namespace CaptureHub.App.Services;

public enum ScreenshotErrorCode
{
	CaptureNotSupported,
	CaptureDeviceUnavailable,
	CaptureSourceUnavailable,
	CaptureAccessDenied,
	CaptureTimeout,
	CaptureFailed,
	InvalidRoot,
	DirectoryCreationFailed,
	DiskFull,
	AccessDenied,
	PathTooLong,
	EncodeFailed,
	WriteFailed,
	VerificationFailed
}
