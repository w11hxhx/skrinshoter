using System;

namespace SkrinshoterApp;

[Flags]
public enum ScreenshotUploadDestination
{
	None = 0,
	Skrinshoter = 1,
	KappaLol = 2, // Reserved for profiles saved before this provider was removed.
	Xyli = 4,
	ZeroXl1r = 8,
	NoikCloud = 16,
	Nuuls = 32,
	Custom = 64,
	KappaGay = 128,
	Defaults = Skrinshoter | Xyli | ZeroXl1r | NoikCloud | Nuuls | Custom,
	All = Defaults | KappaGay
}
