// Copyright (c) Bald Bearded Builder LLC
// Bald Bearded Builder LLC licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

namespace Microsoft.CmdPal.Ext.Weather.Services;

/// <summary>
/// Draws the dock flyout's images. Colors are partly transparent so the same
/// image reads on light and dark themes.
/// </summary>
internal static class FlyoutGraphics
{
	// Drawn at 2x so the images stay crisp on high-DPI displays.
	internal const int ArcWidth = 916;
	internal const int ArcHeight = 340;
	internal const int BarWidth = 340;
	internal const int BarHeight = 12;

	private static readonly PngColor Track = PngColor.FromRgb(150, 150, 150, 0.45f);
	private static readonly PngColor BarTrack = PngColor.FromRgb(150, 150, 150, 0.22f);
	private static readonly PngColor Warm = PngColor.FromRgb(232, 194, 106);
	private static readonly PngColor Cool = PngColor.FromRgb(124, 196, 255);
	private static readonly PngColor SunCore = PngColor.FromRgb(255, 190, 40);
	private static readonly PngColor SunGlow = PngColor.FromRgb(255, 190, 40, 0.25f);

	/// <summary>
	/// Fraction of the day between sunrise and sunset that has passed, clamped
	/// to 0 to 1. This is elapsed daylight, not the sun's real elevation.
	/// </summary>
	public static double DaylightProgress(DateTime now, DateTime sunrise, DateTime sunset)
	{
		if (sunset <= sunrise)
		{
			return 0;
		}

		return Math.Clamp((now - sunrise).TotalSeconds / (sunset - sunrise).TotalSeconds, 0, 1);
	}

	public static string DaylightArc(double progress, bool showSun)
	{
		var canvas = new PngCanvas(ArcWidth, ArcHeight);
		const float cx = ArcWidth / 2f;
		const float baseline = ArcHeight - 20;
		const float radius = 270;

		canvas.StrokeLine(40, baseline, ArcWidth - 40, baseline, 2, Track);
		canvas.StrokeUpperArc(cx, baseline, radius, 1, 4, Track, dashLength: 6, gapLength: 12);
		canvas.StrokeUpperArc(cx, baseline, radius, (float)progress, 7, Warm);

		if (showSun)
		{
			var angle = MathF.PI - (MathF.PI * (float)progress);
			var sunX = cx + (radius * MathF.Cos(angle));
			var sunY = baseline - (radius * MathF.Sin(angle));

			for (var ray = 0; ray < 8; ray++)
			{
				var rayAngle = ray * MathF.PI / 4;
				canvas.StrokeLine(
					sunX + (30 * MathF.Cos(rayAngle)),
					sunY + (30 * MathF.Sin(rayAngle)),
					sunX + (40 * MathF.Cos(rayAngle)),
					sunY + (40 * MathF.Sin(rayAngle)),
					5,
					SunCore);
			}

			canvas.FillCircle(sunX, sunY, 26, SunGlow);
			canvas.FillCircle(sunX, sunY, 21, SunCore);
		}

		return canvas.ToDataUri();
	}

	/// <summary>
	/// A temperature range bar on a shared scale. <paramref name="start"/> and
	/// <paramref name="end"/> are 0 to 1 positions on that scale.
	/// </summary>
	public static string RangeBar(double start, double end, bool cool)
	{
		start = Math.Clamp(start, 0, 1);
		end = Math.Clamp(Math.Max(start, end), 0, 1);

		var canvas = new PngCanvas(BarWidth, BarHeight);
		const float radius = BarHeight / 2f;
		canvas.FillRoundedRect(0, 0, BarWidth, BarHeight, radius, BarTrack);

		var left = (float)(start * (BarWidth - BarHeight));
		var width = (float)((end - start) * (BarWidth - BarHeight)) + BarHeight;
		canvas.FillRoundedRect(left, 0, width, BarHeight, radius, cool ? Cool : Warm);

		return canvas.ToDataUri();
	}
}
