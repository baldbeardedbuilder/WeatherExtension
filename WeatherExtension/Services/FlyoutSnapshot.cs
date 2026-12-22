// Copyright (c) Bald Bearded Builder LLC
// Bald Bearded Builder LLC licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System.Globalization;
using Microsoft.CmdPal.Ext.Weather.Models;

namespace Microsoft.CmdPal.Ext.Weather.Services;

/// <summary>
/// Everything the dock flyout views need, in the pinned location's own time
/// zone. Built fresh each time the flyout opens so countdowns and "next hour"
/// stay current between weather refreshes.
/// </summary>
internal sealed class FlyoutSnapshot
{
	public const int MaxHours = 6;
	public const int MaxDays = 7;

	public required string LocationName { get; init; }

	public required DateTime Now { get; init; }

	public required string TemperatureUnit { get; init; }

	public required string WindSpeedUnit { get; init; }

	public required bool Use24HourClock { get; init; }

	public FlyoutCurrent? Current { get; init; }

	public IReadOnlyList<FlyoutHour> Hours { get; init; } = [];

	public IReadOnlyList<FlyoutDay> Days { get; init; } = [];

	public FlyoutDay? Today => Days.Count > 0 && Days[0].Date == Now.Date ? Days[0] : null;

	public static FlyoutSnapshot Create(
		GeocodingResult location,
		WeatherData? weather,
		ForecastData? forecast,
		HourlyForecastData? hourly,
		string temperatureUnit,
		string windSpeedUnit,
		bool use24HourClock,
		DateTime utcNow)
	{
		ArgumentNullException.ThrowIfNull(location);

		var offset = weather?.UtcOffsetSeconds ?? forecast?.UtcOffsetSeconds ?? hourly?.UtcOffsetSeconds;
		var now = offset.HasValue
			? DateTime.SpecifyKind(utcNow, DateTimeKind.Unspecified).AddSeconds(offset.Value)
			: utcNow.ToLocalTime();

		var days = ReadDays(forecast?.Daily, now);
		var sunTimes = days.Where(d => d.Sunrise.HasValue && d.Sunset.HasValue)
			.Select(d => (d.Sunrise!.Value, d.Sunset!.Value))
			.Concat(ReadSunTimes(hourly?.Daily))
			.ToList();

		FlyoutCurrent? current = null;
		if (weather?.Current is { } c)
		{
			current = new FlyoutCurrent(c.Temperature, c.ApparentTemperature, c.WeatherCode, c.IsDay == 0, c.RelativeHumidity, c.WindSpeed);
		}

		return new FlyoutSnapshot
		{
			LocationName = location.DisplayName,
			Now = now,
			TemperatureUnit = temperatureUnit,
			WindSpeedUnit = windSpeedUnit,
			Use24HourClock = use24HourClock,
			Current = current,
			Hours = ReadHours(hourly?.Hourly, now, sunTimes),
			Days = days,
		};
	}

	private static List<FlyoutDay> ReadDays(DailyForecast? daily, DateTime now)
	{
		var days = new List<FlyoutDay>();
		if (daily?.Time == null)
		{
			return days;
		}

		for (var i = 0; i < daily.Time.Count && days.Count < MaxDays; i++)
		{
			if (!TryParse(daily.Time[i], out var date) || date.Date < now.Date)
			{
				continue;
			}

			if (daily.TemperatureMax == null || i >= daily.TemperatureMax.Count ||
				daily.TemperatureMin == null || i >= daily.TemperatureMin.Count)
			{
				continue;
			}

			days.Add(new FlyoutDay(
				date.Date,
				At(daily.WeatherCode, i) ?? 0,
				daily.TemperatureMax[i],
				daily.TemperatureMin[i],
				At(daily.PrecipitationProbabilityMax, i),
				ParseAt(daily.Sunrise, i),
				ParseAt(daily.Sunset, i)));
		}

		return days;
	}

	private static List<FlyoutHour> ReadHours(HourlyForecast? hourly, DateTime now, List<(DateTime Sunrise, DateTime Sunset)> sunTimes)
	{
		var hours = new List<FlyoutHour>();
		if (hourly?.Time == null || hourly.Temperature == null)
		{
			return hours;
		}

		for (var i = 0; i < hourly.Time.Count && hours.Count < MaxHours; i++)
		{
			if (!TryParse(hourly.Time[i], out var time) || time <= now || i >= hourly.Temperature.Count)
			{
				continue;
			}

			hours.Add(new FlyoutHour(
				time,
				hourly.Temperature[i],
				At(hourly.WeatherCode, i) ?? 0,
				At(hourly.PrecipitationProbability, i),
				IsNight(time, sunTimes)));
		}

		return hours;
	}

	private static IEnumerable<(DateTime Sunrise, DateTime Sunset)> ReadSunTimes(HourlyDailyInfo? daily)
	{
		if (daily?.Sunrise == null || daily.Sunset == null)
		{
			yield break;
		}

		for (var i = 0; i < daily.Sunrise.Count && i < daily.Sunset.Count; i++)
		{
			if (TryParse(daily.Sunrise[i], out var sunrise) && TryParse(daily.Sunset[i], out var sunset))
			{
				yield return (sunrise, sunset);
			}
		}
	}

	private static bool IsNight(DateTime time, List<(DateTime Sunrise, DateTime Sunset)> sunTimes)
	{
		foreach (var (sunrise, sunset) in sunTimes)
		{
			if (sunrise.Date == time.Date)
			{
				return time < sunrise || time >= sunset;
			}
		}

		return false;
	}

	private static T? At<T>(List<T>? values, int index)
		where T : struct
		=> values != null && index < values.Count ? values[index] : null;

	private static DateTime? ParseAt(List<string>? values, int index)
		=> values != null && index < values.Count && TryParse(values[index], out var value) ? value : null;

	private static bool TryParse(string? value, out DateTime result)
		=> DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out result);
}

internal sealed record FlyoutCurrent(double Temperature, double FeelsLike, int WeatherCode, bool IsNight, int Humidity, double WindSpeed);

internal sealed record FlyoutHour(DateTime Time, double Temperature, int WeatherCode, int? PrecipitationProbability, bool IsNight);

internal sealed record FlyoutDay(DateTime Date, int WeatherCode, double High, double Low, int? PrecipitationProbability, DateTime? Sunrise, DateTime? Sunset);
