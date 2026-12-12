using System.Runtime.CompilerServices;

// 01/12/2026: the core's types are internal, as in the app; the desktop app for macOS and Linux
// (QuotaDesk.Desktop, assembly "QuotaDesk") is allowed to use them, like the Probe in the project file.
[assembly: InternalsVisibleTo("QuotaDesk")]
