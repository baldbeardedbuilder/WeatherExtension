// Copyright (c) Bald Bearded Builder LLC
// Bald Bearded Builder LLC licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using BaldBeardedBuilder.WeatherExtension;
using Microsoft.CmdPal.Ext.Weather.Models;
using Microsoft.CmdPal.Ext.Weather.Pages;
using Microsoft.CmdPal.Ext.Weather.Services;
using Microsoft.CommandPalette.Extensions;

namespace Microsoft.CmdPal.Ext.Weather.UnitTests;

[TestClass]
public partial class FlyoutViewTests
{
	// 2026-12-22 18:00 UTC is noon in a UTC-6 location.
	private static readonly DateTime UtcNoonCentral = new(2026, 12, 22, 18, 0, 0, DateTimeKind.Utc);
	private const int CentralOffset = -6 * 3600;

	private static readonly GeocodingResult Location = new()
	{
		Name = "Odenville \"Home\"",
		Admin1 = "Alabama",
		Country = "United States",
		Latitude = 33.68,
		Longitude = -86.40,
	};

	[TestMethod]
	public void Snapshot_UsesTheLocationsTimeZone()
	{
		var snapshot = CreateSnapshot(UtcNoonCentral);

		Assert.AreEqual(new DateTime(2026, 12, 22, 12, 0, 0), snapshot.Now);
		Assert.AreEqual(new DateTime(2026, 12, 22, 13, 0, 0), snapshot.Hours[0].Time,
			"The first hour should be the next one in the location's time zone, not the machine's");
		Assert.AreEqual(new DateTime(2026, 12, 22), snapshot.Today!.Date);
	}

	[TestMethod]
	public void Snapshot_MarksHoursAfterSunsetAsNight()
	{
		var snapshot = CreateSnapshot(UtcNoonCentral);

		Assert.IsFalse(snapshot.Hours.Single(h => h.Time.Hour == 16).IsNight);
		Assert.IsTrue(snapshot.Hours.Single(h => h.Time.Hour == 17).IsNight);
	}

	[TestMethod]
	public void EveryCardView_BindsOnlyKeysItsDataProvides()
	{
		var snapshot = CreateSnapshot(UtcNoonCentral);

		foreach (var view in DockFlyoutViews.All)
		{
			var (template, data) = FlyoutCards.Build(view, snapshot);
			using var templateJson = JsonDocument.Parse(template);
			using var dataJson = JsonDocument.Parse(data);

			foreach (Match match in BindingPattern().Matches(template))
			{
				var key = match.Groups[1].Value;
				Assert.IsTrue(dataJson.RootElement.TryGetProperty(key, out _),
					$"{view} binds ${{{key}}} but its data doesn't have it");
			}
		}
	}

	[TestMethod]
	public void CurrentConditions_HasMoreSpaceBetweenAdjacentSections()
	{
		var snapshot = CreateSnapshot(UtcNoonCentral);
		var views = new[] { DockFlyoutView.Overview, DockFlyoutView.NextHours, DockFlyoutView.Daylight };

		foreach (var view in views)
		{
			var (template, _) = FlyoutCards.Build(view, snapshot);
			using var json = JsonDocument.Parse(template);
			var body = json.RootElement.GetProperty("body");

			Assert.AreEqual("medium", body[1].GetProperty("spacing").GetString(), $"{view}: spacing above current conditions");
			Assert.AreEqual("large", body[2].GetProperty("spacing").GetString(), $"{view}: spacing below current conditions");
			Assert.IsTrue(body[2].GetProperty("separator").GetBoolean(), $"{view}: separator below current conditions");
		}
	}

	[TestMethod]
	public void CardData_EscapesTheLocationName()
	{
		var (_, data) = FlyoutCards.Build(DockFlyoutView.Overview, CreateSnapshot(UtcNoonCentral));

		using var json = JsonDocument.Parse(data);
		Assert.AreEqual(Location.DisplayName, json.RootElement.GetProperty("location").GetString());
	}

	[TestMethod]
	public void CardData_FillsMissingWeatherWithPlaceholders()
	{
		var snapshot = FlyoutSnapshot.Create(Location, null, null, null, "fahrenheit", "mph", false, UtcNoonCentral);

		foreach (var view in DockFlyoutViews.All)
		{
			var (_, data) = FlyoutCards.Build(view, snapshot);
			using var json = JsonDocument.Parse(data);
			Assert.AreEqual("--", json.RootElement.GetProperty("temp").GetString(), $"{view} should show a placeholder temperature");
		}
	}

	[TestMethod]
	public void Daylight_DuringTheDay_CountsDownToSunset()
	{
		var data = DaylightData(UtcNoonCentral);

		Assert.AreEqual(FlyoutCards.Duration(TimeSpan.FromMinutes((4 * 60) + 46)), data["countdown"]);
		Assert.AreEqual(Resources.flyout_until_sunset, data["countdownLabel"]);
		Assert.AreEqual(FlyoutCards.Format(Resources.flyout_longer_tomorrow, FlyoutCards.ShortDuration(TimeSpan.FromSeconds(60))), data["change"]);
	}

	[TestMethod]
	public void Daylight_AfterSunset_CountsDownToTomorrowsSunrise()
	{
		// 20:00 local, after the 16:46 sunset.
		var data = DaylightData(UtcNoonCentral.AddHours(8));

		Assert.AreEqual(FlyoutCards.Duration(TimeSpan.FromMinutes((10 * 60) + 47)), data["countdown"]);
		Assert.AreEqual(Resources.flyout_until_sunrise, data["countdownLabel"]);
	}

	[TestMethod]
	public void DaylightProgress_ClampsOutsideDaylight()
	{
		var sunrise = new DateTime(2026, 12, 22, 6, 0, 0);
		var sunset = new DateTime(2026, 12, 22, 18, 0, 0);

		Assert.AreEqual(0, FlyoutGraphics.DaylightProgress(sunrise.AddHours(-1), sunrise, sunset));
		Assert.AreEqual(0.5, FlyoutGraphics.DaylightProgress(sunrise.AddHours(6), sunrise, sunset), 0.0001);
		Assert.AreEqual(1, FlyoutGraphics.DaylightProgress(sunset.AddHours(1), sunrise, sunset));
	}

	[TestMethod]
	public void DaylightArc_IsAPngDataUri()
	{
		var uri = FlyoutGraphics.DaylightArc(0.4, showSun: true);

		const string prefix = "data:image/png;base64,";
		Assert.IsTrue(uri.StartsWith(prefix, StringComparison.Ordinal));
		var png = Convert.FromBase64String(uri[prefix.Length..]);
		CollectionAssert.AreEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);
		Assert.AreEqual(FlyoutGraphics.ArcWidth, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
		Assert.AreEqual(FlyoutGraphics.ArcHeight, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
	}

	[TestMethod]
	public void Explorer_ListsDaysWithTodayAndTomorrow()
	{
		var items = ForecastExplorerPage.BuildItems(CreateSnapshot(UtcNoonCentral));

		Assert.AreEqual(5, items.Count);
		Assert.AreEqual(Resources.today, items[0].Title);
		Assert.AreEqual(Resources.tomorrow, items[1].Title);
		Assert.IsNotNull(items[0].Details);
	}

	[TestMethod]
	public async Task Explorer_UsesCapturedUnitsAndIgnoresOlderLoads()
	{
		var settings = new WeatherSettingsManager(Path.Combine(Path.GetTempPath(), $"weather-test-explorer-{Guid.NewGuid()}.json"));
		var firstForecast = new TaskCompletionSource<ForecastData?>(TaskCreationOptions.RunContinuationsAsynchronously);
		var secondForecast = new TaskCompletionSource<ForecastData?>(TaskCreationOptions.RunContinuationsAsynchronously);
		var weatherService = new DeferredForecastWeatherService(firstForecast, secondForecast);
		using var page = new ForecastExplorerPage(Location, weatherService, settings);

		var oldLoad = page.LoadAsync();
		settings.Settings.Update("""{"weather.TemperatureUnit":"fahrenheit"}""");
		settings.RaiseSettingsChanged();

		await WaitForAsync(() => weatherService.TemperatureUnitAt(1) is not null);
		Assert.AreEqual("celsius", weatherService.TemperatureUnitAt(0));
		Assert.AreEqual("fahrenheit", weatherService.TemperatureUnitAt(1));

		secondForecast.SetResult(CreateForecast(30, 20));
		await WaitForAsync(() => page.GetItems()[0].Details?.Body?.Contains("30°F", StringComparison.Ordinal) == true);

		firstForecast.SetResult(CreateForecast(10, 0));
		await oldLoad;

		Assert.IsTrue(page.GetItems()[0].Details?.Body?.Contains("30°F", StringComparison.Ordinal) == true);
	}

	[TestMethod]
	public void PrecipitationProbability_UsesPlaceholderForMissingAndPreservesZero()
	{
		Assert.AreEqual("--", WeatherFormatter.PrecipitationProbability(null));
		Assert.AreEqual("0%", WeatherFormatter.PrecipitationProbability(0));
	}

	[TestMethod]
	public void FlyoutView_DefaultsToOverviewAndSavesTheChoice()
	{
		var path = Path.Combine(Path.GetTempPath(), $"weather-test-flyout-{Guid.NewGuid()}.json");
		try
		{
			var settings = new WeatherSettingsManager(path);
			Assert.AreEqual(DockFlyoutView.Overview, settings.FlyoutView);

			settings.SetFlyoutView(DockFlyoutView.Daylight);

			Assert.AreEqual(DockFlyoutView.Daylight, new WeatherSettingsManager(path).FlyoutView);
		}
		finally
		{
			File.Delete(path);
		}
	}

	[TestMethod]
	public void FlyoutView_FailedSaveRestoresPreviousChoice()
	{
		var path = Path.Combine(Path.GetTempPath(), $"weather-test-missing-{Guid.NewGuid()}", "settings.json");
		var settings = new WeatherSettingsManager(path);

		var saveFailed = false;
		try
		{
			settings.SetFlyoutView(DockFlyoutView.Daylight);
		}
		catch (Exception)
		{
			saveFailed = true;
		}

		Assert.IsTrue(saveFailed);
		Assert.AreEqual(DockFlyoutView.Overview, settings.FlyoutView);
	}

	[TestMethod]
	public void FlyoutView_UnknownSettingFallsBackToOverview()
	{
		Assert.AreEqual(DockFlyoutView.Overview, DockFlyoutViews.FromSettingValue("classic"));
		Assert.AreEqual(DockFlyoutView.Explorer, DockFlyoutViews.FromSettingValue("explorer"));
	}

	private static Dictionary<string, string> DaylightData(DateTime utcNow)
	{
		var (_, data) = FlyoutCards.Build(DockFlyoutView.Daylight, CreateSnapshot(utcNow));
		using var json = JsonDocument.Parse(data);
		return json.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
	}

	private static FlyoutSnapshot CreateSnapshot(DateTime utcNow)
	{
		var days = Enumerable.Range(0, 5).Select(i => new DateTime(2026, 12, 22).AddDays(i)).ToList();
		var forecast = new ForecastData
		{
			UtcOffsetSeconds = CentralOffset,
			Daily = new DailyForecast
			{
				Time = days.Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToList(),
				WeatherCode = [2, 0, 3, 61, 3],
				TemperatureMax = [66, 70, 68, 58, 55],
				TemperatureMin = [48, 47, 50, 45, 41],
				PrecipitationProbabilityMax = [10, 0, 20, 75, 30],

				// Today has 9h 59m of daylight; tomorrow gets one more minute.
				Sunrise = days.Select(d => d.AddHours(6).AddMinutes(47).ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture)).ToList(),
				Sunset = days.Select((d, i) => d.AddHours(16).AddMinutes(46 + i).ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture)).ToList(),
			},
		};

		var hours = Enumerable.Range(0, 48).Select(i => new DateTime(2026, 12, 22).AddHours(i)).ToList();
		var hourly = new HourlyForecastData
		{
			UtcOffsetSeconds = CentralOffset,
			Hourly = new HourlyForecast
			{
				Time = hours.Select(h => h.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture)).ToList(),
				Temperature = hours.Select(h => 50.0 + h.Hour).ToList(),
				WeatherCode = hours.Select(_ => 0).ToList(),
				PrecipitationProbability = hours.Select(_ => 10).ToList(),
			},
		};

		var weather = new WeatherData
		{
			UtcOffsetSeconds = CentralOffset,
			Current = new CurrentWeather { Temperature = 62, ApparentTemperature = 60, WeatherCode = 2, RelativeHumidity = 71, WindSpeed = 4.1, IsDay = 1 },
		};

		return FlyoutSnapshot.Create(Location, weather, forecast, hourly, "fahrenheit", "mph", false, utcNow);
	}

	private static ForecastData CreateForecast(double high, double low)
	{
		var today = DateTime.UtcNow.Date;
		return new ForecastData
		{
			UtcOffsetSeconds = 0,
			Daily = new DailyForecast
			{
				Time = [today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)],
				WeatherCode = [0],
				TemperatureMax = [high],
				TemperatureMin = [low],
			},
		};
	}

	private static async Task WaitForAsync(Func<bool> condition)
	{
		for (var i = 0; i < 200; i++)
		{
			if (condition())
			{
				return;
			}

			await Task.Delay(10);
		}

		Assert.Fail("The expected asynchronous operation did not complete.");
	}

	private sealed class DeferredForecastWeatherService(
		TaskCompletionSource<ForecastData?> firstForecast,
		TaskCompletionSource<ForecastData?> secondForecast) : IWeatherService
	{
		private readonly string?[] _temperatureUnits = new string?[2];
		private int _forecastRequestCount;

		public string? TemperatureUnitAt(int index) => Volatile.Read(ref _temperatureUnits[index]);

		public Task<WeatherData?> GetCurrentWeatherAsync(
			double latitude,
			double longitude,
			string temperatureUnit = "celsius",
			string windSpeedUnit = "kmh",
			CancellationToken ct = default)
			=> Task.FromResult<WeatherData?>(null);

		public Task<ForecastData?> GetForecastAsync(
			double latitude,
			double longitude,
			string temperatureUnit = "celsius",
			CancellationToken ct = default)
		{
			var index = Interlocked.Increment(ref _forecastRequestCount) - 1;
			Volatile.Write(ref _temperatureUnits[index], temperatureUnit);
			return index switch
			{
				0 => firstForecast.Task,
				1 => secondForecast.Task,
				_ => throw new InvalidOperationException("Unexpected forecast request."),
			};
		}

		public Task<HourlyForecastData?> GetHourlyForecastAsync(
			double latitude,
			double longitude,
			string temperatureUnit = "celsius",
			string windSpeedUnit = "kmh",
			CancellationToken ct = default)
			=> Task.FromResult<HourlyForecastData?>(null);
	}

	[GeneratedRegex(@"\$\{([A-Za-z0-9]+)\}")]
	private static partial Regex BindingPattern();
}
