// Copyright (c) Bald Bearded Builder LLC
// Bald Bearded Builder LLC licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using BaldBeardedBuilder.WeatherExtension;
using Microsoft.CmdPal.Ext.Weather.Models;

namespace Microsoft.CmdPal.Ext.Weather.Services;

/// <summary>
/// Builds the Adaptive Cards for the dock flyout views. The new dock flyout
/// gives a page 498 px of width and about 460 px of height, so every layout
/// here is sized for that. Templates only hold layout and <c>${key}</c>
/// bindings; every string goes through the data JSON so it's escaped.
/// </summary>
internal static class FlyoutCards
{
	internal const int OverviewHours = 3;
	internal const int OverviewDays = 3;
	internal const int NextHoursCount = 6;
	internal const int OutlookDays = 5;

	private const string Placeholder = "--";
	private const string Subtle = ",\"isSubtle\":true";
	private const string Small = ",\"size\":\"small\"";
	private const string Large = ",\"size\":\"large\"";
	private const string ExtraLarge = ",\"size\":\"extraLarge\"";
	private const string Bold = ",\"weight\":\"bolder\"";
	private const string Light = ",\"weight\":\"lighter\"";
	private const string Center = ",\"horizontalAlignment\":\"center\"";
	private const string Right = ",\"horizontalAlignment\":\"right\"";
	private const string Wrap = ",\"wrap\":true";
	private const string NoSpacing = ",\"spacing\":\"none\"";
	private const string SmallSpacing = ",\"spacing\":\"small\"";
	private const string MediumSpacing = ",\"spacing\":\"medium\"";
	private const string Accent = ",\"color\":\"accent\"";
	private const string VerticalCenter = ",\"verticalContentAlignment\":\"center\"";
	private const string Emphasis = ",\"style\":\"emphasis\"";
	private const string Separator = ",\"separator\":true,\"spacing\":\"medium\"";
	private const string LargeSeparator = ",\"separator\":true,\"spacing\":\"large\"";

	public static (string Template, string Data) Build(DockFlyoutView view, FlyoutSnapshot snapshot) => view switch
	{
		DockFlyoutView.Glance => (GlanceTemplate, Glance(snapshot)),
		DockFlyoutView.NextHours => (NextHoursTemplate, NextHours(snapshot)),
		DockFlyoutView.DailyOutlook => (DailyOutlookTemplate, DailyOutlook(snapshot)),
		DockFlyoutView.Daylight => (DaylightTemplate, Daylight(snapshot)),
		_ => (OverviewTemplate, Overview(snapshot)),
	};

	public static (string Template, string Data) Message(string title, string message)
		=> (MessageTemplate, Json(new() { ["title"] = title, ["message"] = message }));

	internal static string OverviewTemplate { get; } = Card(
		Header("highLow"),
		ColumnSet(
			MediumSpacing,
			Column("\"auto\"", Text("icon", ExtraLarge), VerticalCenter),
			Column("\"auto\"", Text("temp", ExtraLarge + Light), VerticalCenter),
			Column("\"stretch\"", Text("condition", Bold + Wrap) + "," + Text("details", Subtle + Small + Wrap + NoSpacing), VerticalCenter)),
		ColumnSet(
			LargeSeparator,
			Column("\"stretch\"", Text("hoursLabel", Subtle + Small) + "," + Tiles("h", OverviewHours, "Precip", Accent)),
			Column("\"stretch\"", Text("daysLabel", Subtle + Small) + "," + Tiles("d", OverviewDays, "Low", Subtle), MediumSpacing)));

	internal static string GlanceTemplate { get; } = Card(
		ColumnSet(
			string.Empty,
			Column("\"stretch\"", Text("location", Large + Bold + Wrap)),
			Column("\"auto\"", Text("localTime", Subtle + Small), VerticalCenter)),
		ColumnSet(
			MediumSpacing,
			Column("\"auto\"", Text("icon", ExtraLarge), VerticalCenter),
			Column("\"auto\"", Text("temp", ExtraLarge + Light), VerticalCenter),
			Column("\"stretch\"", Text("condition", Bold + Right + Wrap) + "," + Text("feelsLike", Subtle + Right + Wrap + NoSpacing), VerticalCenter)),
		Text("stats", Subtle + Wrap + MediumSpacing));

	internal static string NextHoursTemplate { get; } = Card(
		Header("highLow"),
		ColumnSet(
			MediumSpacing,
			Column("\"auto\"", Text("temp", ExtraLarge + Light), VerticalCenter),
			Column("\"stretch\"", Text("condition", Bold + Wrap) + "," + Text("details", Subtle + Small + Wrap + NoSpacing), VerticalCenter),
			Column("\"auto\"", Text("icon", ExtraLarge), VerticalCenter)),
		Container(LargeSeparator, Tiles("h", NextHoursCount, "Precip", Accent)),
		Text("footer", Subtle + Small + Wrap + MediumSpacing));

	internal static string DailyOutlookTemplate { get; } = Card(
		ColumnSet(
			string.Empty,
			Column("\"stretch\"", Text("location", Large + Bold + Wrap)),
			Column("\"auto\"", Text("icon", Large), VerticalCenter)),
		Text("now", Subtle + Wrap + NoSpacing),
		ColumnSet(
			MediumSpacing,
			Stat("wind"),
			Stat("humidity"),
			Stat("sunrise"),
			Stat("sunset")),
		ColumnSet(
			Separator,
			Column("\"stretch\"", Text("daysLabel", Small + Bold)),
			Column("\"auto\"", Text("legend", Small + Subtle))),
		string.Join(',', Enumerable.Range(0, OutlookDays).Select(DayRow)));

	internal static string DaylightTemplate { get; } = Card(
		ColumnSet(
			string.Empty,
			Column("\"stretch\"", Text("location", Large + Bold + Wrap)),
			Column("\"auto\"", Text("date", Subtle + Small), VerticalCenter)),
		ColumnSet(
			MediumSpacing,
			Column("\"auto\"", Text("icon", Large), VerticalCenter),
			Column("\"auto\"", Text("temp", ExtraLarge + Light), VerticalCenter),
			Column("\"stretch\"", Text("condition", Subtle + Right + Wrap), VerticalCenter)),
		"{\"type\":\"Container\"" + LargeSeparator + ",\"minHeight\":\"170px\","
			+ "\"verticalContentAlignment\":\"bottom\","
			+ "\"backgroundImage\":{\"url\":\"${arc}\",\"fillMode\":\"cover\",\"horizontalAlignment\":\"center\",\"verticalAlignment\":\"bottom\"},"
			+ "\"items\":[" + Text("countdown", ExtraLarge + Light + Center) + "," + Text("countdownLabel", Small + Subtle + Center + NoSpacing)
			+ "," + Text("spacer", Small + NoSpacing) + "]}",
		ColumnSet(
			NoSpacing,
			Column("\"stretch\"", Text("sunrise", Small + Subtle)),
			Column("\"stretch\"", Text("sunset", Small + Subtle + Right))),
		ColumnSet(
			SmallSpacing,
			Column("\"stretch\"", Text("total", Small + Bold)),
			Column("\"stretch\"", Text("change", Small + Subtle + Right))));

	private static string MessageTemplate { get; } = Card(
		Text("title", Large + Bold + Wrap),
		Text("message", Subtle + Wrap));

	private static string Overview(FlyoutSnapshot s)
	{
		var data = CurrentData(s);
		data["highLow"] = HighLow(s.Today);
		data["details"] = Details(s, includeHumidity: true);
		data["hoursLabel"] = Format(Resources.card_section_next_hours, OverviewHours);
		data["daysLabel"] = Format(Resources.card_section_day_forecast, OverviewDays);

		for (var i = 0; i < OverviewHours; i++)
		{
			var hour = i < s.Hours.Count ? s.Hours[i] : null;
			data[$"h{i}Label"] = hour is null ? Placeholder : WeatherFormatter.Hour(hour.Time, s.Use24HourClock);
			data[$"h{i}Icon"] = hour is null ? Placeholder : Emoji(hour.WeatherCode, hour.IsNight);
			data[$"h{i}Temp"] = hour is null ? Placeholder : Degrees(hour.Temperature);
			data[$"h{i}Precip"] = hour is null ? Placeholder : WeatherFormatter.PrecipitationProbability(hour.PrecipitationProbability);
		}

		var upcoming = s.Days.Where(d => d.Date > s.Now.Date).ToList();
		for (var i = 0; i < OverviewDays; i++)
		{
			var day = i < upcoming.Count ? upcoming[i] : null;
			data[$"d{i}Label"] = day is null ? Placeholder : day.Date.ToString("ddd", CultureInfo.CurrentCulture);
			data[$"d{i}Icon"] = day is null ? Placeholder : Emoji(day.WeatherCode, isNight: false);
			data[$"d{i}Temp"] = day is null ? Placeholder : Degrees(day.High);
			data[$"d{i}Low"] = day is null ? Placeholder : Degrees(day.Low);
		}

		return Json(data);
	}

	private static string Glance(FlyoutSnapshot s)
	{
		var data = CurrentData(s);
		data["localTime"] = Format("{0}, {1}", s.Now.ToString("dddd", CultureInfo.CurrentCulture), Clock(s.Now, s.Use24HourClock));
		data["feelsLike"] = s.Current is null
			? Placeholder
			: Format("{0} {1}", Resources.feels_like, WeatherFormatter.Temperature(s.Current.FeelsLike, s.TemperatureUnit));

		var stats = new List<string> { HighLow(s.Today) };
		if (s.Current != null)
		{
			stats.Add(Format("{0} {1}", Resources.wind_speed, WeatherFormatter.Wind(s.Current.WindSpeed, s.WindSpeedUnit)));
			stats.Add(Format("{0} {1}", Resources.humidity, WeatherFormatter.Humidity(s.Current.Humidity)));
		}

		data["stats"] = string.Join("   ·   ", stats);
		return Json(data);
	}

	private static string NextHours(FlyoutSnapshot s)
	{
		var data = CurrentData(s);
		data["highLow"] = HighLow(s.Today);
		data["details"] = Details(s, includeHumidity: false);

		for (var i = 0; i < NextHoursCount; i++)
		{
			var hour = i < s.Hours.Count ? s.Hours[i] : null;
			data[$"h{i}Label"] = hour is null ? Placeholder : WeatherFormatter.Hour(hour.Time, s.Use24HourClock);
			data[$"h{i}Icon"] = hour is null ? Placeholder : Emoji(hour.WeatherCode, hour.IsNight);
			data[$"h{i}Temp"] = hour is null ? Placeholder : Degrees(hour.Temperature);
			data[$"h{i}Precip"] = hour is null ? Placeholder : WeatherFormatter.PrecipitationProbability(hour.PrecipitationProbability);
		}

		var next = NextSunEvent(s);
		data["footer"] = next switch
		{
			null => string.Empty,
			{ IsSunset: true } => Format("🌇  {0}", Format(Resources.flyout_sunset_at, Clock(next.Value.Time, s.Use24HourClock))),
			_ => Format("🌅  {0}", Format(Resources.flyout_sunrise_at, Clock(next.Value.Time, s.Use24HourClock))),
		};

		return Json(data);
	}

	private static string DailyOutlook(FlyoutSnapshot s)
	{
		var data = CurrentData(s);
		data["now"] = s.Current is null
			? Placeholder
			: WeatherFormatter.FeelsLikeSubtitle(
				Icons.GetWeatherDescription(s.Current.WeatherCode),
				WeatherFormatter.Temperature(s.Current.Temperature, s.TemperatureUnit),
				WeatherFormatter.Temperature(s.Current.FeelsLike, s.TemperatureUnit));
		data["windLabel"] = Resources.wind_speed;
		data["wind"] = s.Current is null ? Placeholder : WeatherFormatter.Wind(s.Current.WindSpeed, s.WindSpeedUnit, decimals: 0);
		data["humidityLabel"] = Resources.humidity;
		data["humidity"] = s.Current is null ? Placeholder : WeatherFormatter.Humidity(s.Current.Humidity);
		data["sunriseLabel"] = Resources.flyout_sunrise;
		data["sunrise"] = s.Today?.Sunrise is { } sunrise ? Clock(sunrise, s.Use24HourClock) : Placeholder;
		data["sunsetLabel"] = Resources.flyout_sunset;
		data["sunset"] = s.Today?.Sunset is { } sunset ? Clock(sunset, s.Use24HourClock) : Placeholder;
		data["daysLabel"] = Format(Resources.card_section_day_forecast, OutlookDays);
		data["legend"] = Resources.flyout_daily_legend;

		var days = s.Days.Take(OutlookDays).ToList();
		var coolest = days.Count > 0 ? days.Min(d => d.Low) : 0;
		var warmest = days.Count > 0 ? days.Max(d => d.High) : 1;
		var span = Math.Max(warmest - coolest, 1);

		for (var i = 0; i < OutlookDays; i++)
		{
			var day = i < days.Count ? days[i] : null;
			data[$"d{i}Label"] = day is null ? Placeholder : DayName(day.Date, s.Now, "ddd");
			data[$"d{i}Icon"] = day is null ? Placeholder : Emoji(day.WeatherCode, isNight: false);
			data[$"d{i}Precip"] = day is null ? Placeholder : WeatherFormatter.PrecipitationProbability(day.PrecipitationProbability);
			data[$"d{i}Low"] = day is null ? Placeholder : Degrees(day.Low);
			data[$"d{i}High"] = day is null ? Placeholder : Degrees(day.High);
			data[$"d{i}Bar"] = day is null
				? FlyoutGraphics.RangeBar(0, 0, cool: false)
				: FlyoutGraphics.RangeBar((day.Low - coolest) / span, (day.High - coolest) / span, cool: (day.PrecipitationProbability ?? 0) >= 50);
		}

		return Json(data);
	}

	private static string Daylight(FlyoutSnapshot s)
	{
		var data = CurrentData(s);
		data["date"] = s.Now.ToString("M", CultureInfo.CurrentCulture);
		data["condition"] = s.Current is null ? Placeholder : Icons.GetWeatherDescription(s.Current.WeatherCode);
		data["spacer"] = " ";

		var today = s.Today;
		if (today?.Sunrise is not { } sunrise || today.Sunset is not { } sunset || sunset <= sunrise)
		{
			data["arc"] = FlyoutGraphics.DaylightArc(0, showSun: false);
			data["countdown"] = Placeholder;
			data["countdownLabel"] = Resources.flyout_daylight_unavailable;
			data["sunrise"] = string.Empty;
			data["sunset"] = string.Empty;
			data["total"] = string.Empty;
			data["change"] = string.Empty;
			return Json(data);
		}

		var isDaytime = s.Now >= sunrise && s.Now < sunset;
		var progress = FlyoutGraphics.DaylightProgress(s.Now, sunrise, sunset);
		data["arc"] = FlyoutGraphics.DaylightArc(progress, showSun: isDaytime);

		var next = NextSunEvent(s);
		data["countdown"] = next is null ? Placeholder : Duration(next.Value.Time - s.Now);
		data["countdownLabel"] = next is { IsSunset: true } ? Resources.flyout_until_sunset : Resources.flyout_until_sunrise;
		data["sunrise"] = Format("{0} {1}", Resources.flyout_sunrise, Clock(sunrise, s.Use24HourClock));
		data["sunset"] = Format("{0} {1}", Resources.flyout_sunset, Clock(sunset, s.Use24HourClock));

		var daylight = sunset - sunrise;
		data["total"] = Format("{0} {1}", Resources.flyout_total_daylight, Duration(daylight));
		data["change"] = string.Empty;

		var tomorrow = s.Days.FirstOrDefault(d => d.Date == s.Now.Date.AddDays(1));
		if (tomorrow?.Sunrise is { } nextSunrise && tomorrow.Sunset is { } nextSunset && nextSunset > nextSunrise)
		{
			var change = (nextSunset - nextSunrise) - daylight;
			var amount = ShortDuration(change.Duration());
			data["change"] = Math.Abs(change.TotalSeconds) < 1
				? string.Empty
				: change > TimeSpan.Zero
					? Format(Resources.flyout_longer_tomorrow, amount)
					: Format(Resources.flyout_shorter_tomorrow, amount);
		}

		return Json(data);
	}

	private static Dictionary<string, string> CurrentData(FlyoutSnapshot s)
	{
		var current = s.Current;
		return new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["location"] = s.LocationName,
			["icon"] = current is null ? Placeholder : Emoji(current.WeatherCode, current.IsNight),
			["temp"] = current is null ? Placeholder : WeatherFormatter.Temperature(current.Temperature, s.TemperatureUnit),
			["condition"] = current is null ? Resources.card_condition_unknown : Icons.GetWeatherDescription(current.WeatherCode),
		};
	}

	private static string Details(FlyoutSnapshot s, bool includeHumidity)
	{
		if (s.Current is not { } current)
		{
			return string.Empty;
		}

		var parts = new List<string>
		{
			Format("{0} {1}", Resources.feels_like, WeatherFormatter.Temperature(current.FeelsLike, s.TemperatureUnit)),
		};

		if (includeHumidity)
		{
			parts.Add(Format("{0} {1}", Resources.humidity, WeatherFormatter.Humidity(current.Humidity)));
		}

		parts.Add(Format("{0} {1}", Resources.wind_speed, WeatherFormatter.Wind(current.WindSpeed, s.WindSpeedUnit)));
		return string.Join(" · ", parts);
	}

	private static string HighLow(FlyoutDay? today)
		=> today is null
			? Placeholder
			: Format("{0} {1} · {2} {3}", Resources.high, Degrees(today.High), Resources.low, Degrees(today.Low));

	/// <summary>
	/// The next sunrise or sunset after now, whichever comes first.
	/// </summary>
	internal static (DateTime Time, bool IsSunset)? NextSunEvent(FlyoutSnapshot s)
	{
		foreach (var day in s.Days)
		{
			if (day.Sunrise is { } sunrise && sunrise > s.Now)
			{
				return (sunrise, false);
			}

			if (day.Sunset is { } sunset && sunset > s.Now)
			{
				return (sunset, true);
			}
		}

		return null;
	}

	internal static string Emoji(int weatherCode, bool isNight) => weatherCode switch
	{
		0 => isNight ? "🌙" : "☀️",
		1 or 2 => isNight ? "🌙" : "🌤️",
		3 => "⛅",
		45 or 48 => "🌫️",
		51 or 53 or 55 => "🌦️",
		56 or 57 or 61 or 63 or 65 or 66 or 67 => "🌧️",
		71 or 73 or 75 or 77 => "❄️",
		80 or 81 or 82 => "🌦️",
		85 or 86 => "🌨️",
		95 or 96 or 99 => "⛈️",
		_ => "🌤️",
	};

	internal static string Degrees(double value)
	{
		var rounded = Math.Round(value, MidpointRounding.AwayFromZero);
		if (rounded == 0)
		{
			rounded = 0;
		}

		return Format("{0:F0}°", rounded);
	}

	internal static string Clock(DateTime time, bool use24HourClock)
		=> time.ToString(use24HourClock ? "HH:mm" : "h:mm tt", CultureInfo.CurrentCulture);

	internal static string Duration(TimeSpan span)
	{
		var minutes = Math.Max(0, (int)Math.Round(span.TotalMinutes));
		return Format(Resources.flyout_duration_hours_minutes, minutes / 60, minutes % 60);
	}

	internal static string ShortDuration(TimeSpan span)
	{
		var seconds = (int)Math.Round(span.TotalSeconds);
		return seconds < 60
			? Format(Resources.flyout_duration_seconds, seconds)
			: Format(Resources.flyout_duration_minutes_seconds, seconds / 60, seconds % 60);
	}

	internal static string DayName(DateTime date, DateTime now, string format)
		=> date.Date == now.Date ? Resources.today : date.ToString(format, CultureInfo.CurrentCulture);

	internal static string Format(string format, params object?[] args)
		=> string.Format(CultureInfo.CurrentCulture, format, args);

	private static string Json(Dictionary<string, string> data)
	{
		using var stream = new MemoryStream();
		using (var writer = new Utf8JsonWriter(stream))
		{
			writer.WriteStartObject();
			foreach (var (key, value) in data)
			{
				writer.WriteString(key, value);
			}

			writer.WriteEndObject();
		}

		return Encoding.UTF8.GetString(stream.ToArray());
	}

	private static string Card(params string[] body)
		=> "{\"type\":\"AdaptiveCard\",\"$schema\":\"http://adaptivecards.io/schemas/adaptive-card.json\",\"version\":\"1.5\",\"body\":["
			+ string.Join(',', body.Where(b => b.Length > 0)) + "]}";

	private static string Text(string key, string attributes = "")
		=> "{\"type\":\"TextBlock\",\"text\":\"${" + key + "}\"" + attributes + "}";

	private static string Column(string width, string items, string attributes = "")
		=> "{\"type\":\"Column\",\"width\":" + width + attributes + ",\"items\":[" + items + "]}";

	private static string ColumnSet(string attributes, params string[] columns)
		=> "{\"type\":\"ColumnSet\"" + attributes + ",\"columns\":[" + string.Join(',', columns) + "]}";

	private static string Container(string attributes, string items)
		=> "{\"type\":\"Container\"" + attributes + ",\"items\":[" + items + "]}";

	private static string Header(string rightKey)
		=> ColumnSet(
			string.Empty,
			Column("\"stretch\"", Text("location", Large + Bold + Wrap)),
			Column("\"auto\"", Text(rightKey, Subtle), VerticalCenter));

	private static string Stat(string key)
		=> Column("\"stretch\"", Text(key + "Label", Small + Subtle) + "," + Text(key, Bold + NoSpacing));

	/// <summary>
	/// A row of emphasis tiles: label, icon, temperature, then a fourth line
	/// (rain chance for hours, the low for days).
	/// </summary>
	private static string Tiles(string prefix, int count, string lastKey, string lastAttributes)
		=> ColumnSet(
			SmallSpacing,
			Enumerable.Range(0, count).Select(i => Column(
				"\"stretch\"",
				Text($"{prefix}{i}Label", Small + Bold + Center)
					+ "," + Text($"{prefix}{i}Icon", Large + Center + NoSpacing)
					+ "," + Text($"{prefix}{i}Temp", Bold + Center + NoSpacing)
					+ "," + Text($"{prefix}{i}{lastKey}", Small + Center + NoSpacing + lastAttributes),
				Emphasis + (i > 0 ? SmallSpacing : string.Empty))).ToArray());

	private static string DayRow(int i)
		=> ColumnSet(
			SmallSpacing,
			Column("\"52px\"", Text($"d{i}Label"), VerticalCenter),
			Column("\"28px\"", Text($"d{i}Icon", ",\"size\":\"medium\""), VerticalCenter),
			Column("\"40px\"", Text($"d{i}Precip", Small + Accent), VerticalCenter),
			Column("\"36px\"", Text($"d{i}Low", Subtle), VerticalCenter),
			Column("\"stretch\"", "{\"type\":\"Image\",\"url\":\"${d" + i + "Bar}\",\"size\":\"stretch\"}", VerticalCenter),
			Column("\"40px\"", Text($"d{i}High", Bold + Right), VerticalCenter));
}
