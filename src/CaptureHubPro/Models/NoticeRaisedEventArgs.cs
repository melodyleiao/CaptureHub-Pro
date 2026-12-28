namespace CaptureHub.App.Models;

public sealed record NoticeRaisedEventArgs(string Message, NoticeKind Kind);
