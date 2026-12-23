// Copyright (c) Bald Bearded Builder LLC
// Bald Bearded Builder LLC licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System.IO;
using BaldBeardedBuilder.WeatherExtension;
using Microsoft.CmdPal.Ext.Weather.DockBands;
using Microsoft.CmdPal.Ext.Weather.Models;
using Microsoft.CmdPal.Ext.Weather.Pages;
using Microsoft.CmdPal.Ext.Weather.Services;
using Microsoft.CmdPal.Ext.Weather.UnitTests.TestDoubles;

namespace Microsoft.CmdPal.Ext.Weather.UnitTests;

/// <summary>
/// Regression tests for issue #159: a pinned dock band that failed while the
/// PC was offline must recover once the internet comes back.
/// </summary>
[TestClass]
public class DockBandReconnectTests
{
	private const string CurrentWeatherJson = """
		{
			"latitude": 33.68,
			"longitude": -86.40,
			"current": {
				"time": "2026-12-23T12:00",
				"temperature_2m": 21.0,
				"relative_humidity_2m": 60,
				"apparent_temperature": 21.0,
				"weather_code": 0,
				"wind_speed_10m": 5.0,
				"wind_direction_10m": 180,
				"is_day": 1
			}
		}
		""";

	private static readonly GeocodingResult Location = new()
	{
		Name = "Odenville",
		Admin1 = "Alabama",
		Country = "United States",
		Latitude = 33.68,
		Longitude = -86.40,
	};

	private string _settingsPath = string.Empty;

	[TestInitialize]
	public void Setup()
	{
		_settingsPath = Path.Combine(Path.GetTempPath(), $"weather-test-reconnect-{Guid.NewGuid()}.json");
	}

	[TestCleanup]
	public void Cleanup()
	{
		if (File.Exists(_settingsPath))
		{
			File.Delete(_settingsPath);
		}
	}

	[TestMethod]
	public void Monitor_RaisesOnlyWhenInternetComesBack()
	{
		using var monitor = new NetworkConnectivityMonitor(listenForNetworkChanges: false);
		var restoredCount = 0;
		monitor.InternetRestored += (_, _) => restoredCount++;

		monitor.UpdateInternetState(false);
		monitor.UpdateInternetState(true);
		monitor.UpdateInternetState(true);

		Assert.AreEqual(1, restoredCount);
	}

	[TestMethod]
	public async Task Band_FailedWhileOffline_RecoversWhenInternetReturns()
	{
		var network = new FakeNetwork();
		using var monitor = new NetworkConnectivityMonitor(listenForNetworkChanges: false);
		using var band = CreateBand(network, monitor);

		await WaitForFailureAsync(band);

		network.IsOnline = true;
		monitor.UpdateInternetState(true);

		await AsyncTestHelper.WaitUntilAsync(() => band.Title, title => title.Contains("21", StringComparison.Ordinal));
		Assert.AreEqual(Location.DisplayName, band.Subtitle);
	}

	[TestMethod]
	public async Task Band_ReconnectBeforeApiIsReachable_RetriesUntilWeatherLoads()
	{
		var network = new FakeNetwork();
		using var monitor = new NetworkConnectivityMonitor(listenForNetworkChanges: false);
		using var band = CreateBand(network, monitor);
		band.ReconnectRetryDelays = [TimeSpan.Zero, TimeSpan.Zero];

		await WaitForFailureAsync(band);

		network.IsOnline = true;
		network.CurrentWeatherFailuresRemaining = 1;
		await band.RefreshAfterReconnectAsync();

		StringAssert.Contains(band.Title, "21");
		Assert.AreEqual(0, network.CurrentWeatherFailuresRemaining);
	}

	[TestMethod]
	public async Task Band_ReconnectWhileHealthyUpdateIsInFlight_RetriesWhenThatUpdateFails()
	{
		var network = new FakeNetwork { IsOnline = true };
		using var monitor = new NetworkConnectivityMonitor(listenForNetworkChanges: false);
		var settings = new WeatherSettingsManager(_settingsPath);
		using var band = CreateBand(network, monitor, settings);
		band.ReconnectRetryDelays = [];

		await AsyncTestHelper.WaitUntilAsync(() => band.Title, title => title.Contains("°C", StringComparison.Ordinal));

		// Changing units forces a real request, which we hold open and then fail.
		var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		network.Hold = hold;
		settings.Settings.Update("""{"weather.TemperatureUnit":"fahrenheit"}""");
		settings.RaiseSettingsChanged();
		await AsyncTestHelper.WaitUntilAsync(() => network.HeldCount, count => count >= 2);

		monitor.UpdateInternetState(true);
		network.Hold = null;
		hold.SetResult();

		await AsyncTestHelper.WaitUntilAsync(() => band.Title, title => title.Contains("°F", StringComparison.Ordinal));
		Assert.AreEqual(Location.DisplayName, band.Subtitle);
	}

	[TestMethod]
	public async Task Band_PendingReconnectRetry_StopsWhenAnotherRefreshSucceeds()
	{
		var network = new FakeNetwork();
		using var monitor = new NetworkConnectivityMonitor(listenForNetworkChanges: false);
		var settings = new WeatherSettingsManager(_settingsPath);
		using var band = CreateBand(network, monitor, settings);
		band.ReconnectRetryDelays = [TimeSpan.FromMilliseconds(500)];

		await WaitForFailureAsync(band);

		network.IsOnline = true;
		network.CurrentWeatherFailuresRemaining = 1;
		var retries = band.RefreshAfterReconnectAsync();
		await AsyncTestHelper.WaitUntilAsync(() => network.CurrentWeatherFailuresRemaining, remaining => remaining <= 0);
		await AsyncTestHelper.WaitUntilAsync(() => GetField<int>(band, "_isUpdating"), updating => updating == 0);

		settings.Settings.Update("""{"weather.TemperatureUnit":"fahrenheit"}""");
		settings.RaiseSettingsChanged();
		await AsyncTestHelper.WaitUntilAsync(() => band.Title, title => title.Contains("°F", StringComparison.Ordinal));
		var requestAfterRecovery = GetField<CancellationTokenSource>(band, "_cts");

		await retries;

		Assert.AreSame(requestAfterRecovery, GetField<CancellationTokenSource>(band, "_cts"),
			"A leftover retry should not cancel or replace the request after the band recovered");
	}

	[TestMethod]
	public async Task Band_StaleUpdateFailingAfterReconnectLoopStarts_DoesNotRestartRetries()
	{
		var network = new FakeNetwork();
		using var monitor = new NetworkConnectivityMonitor(listenForNetworkChanges: false);
		var settings = new WeatherSettingsManager(_settingsPath);
		using var band = CreateBand(network, monitor, settings);

		await WaitForFailureAsync(band);

		// Start an update before the reconnect. Its API call fails and it
		// parks in the connectivity probe, which is where the reconnect
		// cancels it, so the probe comes back null instead of throwing.
		var probeHold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		network.IsOnline = true;
		network.CurrentWeatherFailuresRemaining = 1000;
		network.ProbeHold = probeHold;
		settings.Settings.Update("""{"weather.TemperatureUnit":"fahrenheit"}""");
		settings.RaiseSettingsChanged();
		await AsyncTestHelper.WaitUntilAsync(() => network.ProbeHeldCount, count => count >= 1);

		monitor.UpdateInternetState(true);
		var loop = GetField<CancellationTokenSource?>(band, "_reconnectCts");
		var loopRequest = GetField<CancellationTokenSource>(band, "_cts");
		Assert.IsNotNull(loop);

		// Let every probe finish so the stale update runs to completion.
		network.ProbeHold = null;
		probeHold.SetResult();
		await Task.Delay(500);

		Assert.AreSame(loop, GetField<CancellationTokenSource?>(band, "_reconnectCts"),
			"A stale update must not start a second reconnect loop");
		Assert.AreSame(loopRequest, GetField<CancellationTokenSource>(band, "_cts"),
			"A stale update must not cancel the reconnect loop's request");
	}

	private PinnedWeatherBand CreateBand(FakeNetwork network, NetworkConnectivityMonitor monitor, WeatherSettingsManager? settings = null)
	{
		settings ??= new WeatherSettingsManager(_settingsPath);
		var weatherService = new OpenMeteoService(network);
		var card = new WeatherBandCard(weatherService, new StubGeocodingService(), settings, fixedLocation: Location);
		return new PinnedWeatherBand(Location, weatherService, settings, card, monitor);
	}

	private static T GetField<T>(PinnedWeatherBand band, string name)
		=> (T)typeof(PinnedWeatherBand)
			.GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
			.GetValue(band)!;

	private static Task<string> WaitForFailureAsync(PinnedWeatherBand band)
		=> AsyncTestHelper.WaitUntilAsync(
			() => band.Subtitle,
			subtitle => subtitle.Contains(Resources.weather_service_error, StringComparison.Ordinal));

	private sealed class FakeNetwork : HttpMessageHandler
	{
		private int _currentWeatherFailuresRemaining;
		private int _heldCount;
		private int _probeHeldCount;
		private volatile TaskCompletionSource? _probeHold;
		private volatile TaskCompletionSource? _hold;

		public volatile bool IsOnline;

		public int CurrentWeatherFailuresRemaining
		{
			get => Volatile.Read(ref _currentWeatherFailuresRemaining);
			set => Volatile.Write(ref _currentWeatherFailuresRemaining, value);
		}

		// While set, current-weather requests wait for it and then fail.
		public TaskCompletionSource? Hold
		{
			get => _hold;
			set => _hold = value;
		}

		public int HeldCount => Volatile.Read(ref _heldCount);

		// While set, connectivity probes wait for it (honoring cancellation).
		public TaskCompletionSource? ProbeHold
		{
			get => _probeHold;
			set => _probeHold = value;
		}

		public int ProbeHeldCount => Volatile.Read(ref _probeHeldCount);

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			if (!IsOnline)
			{
				throw new HttpRequestException("No such host is known.");
			}

			var isCurrentWeather = request.RequestUri?.Query.Contains("current=", StringComparison.Ordinal) == true;
			if (!isCurrentWeather)
			{
				var probeHold = ProbeHold;
				if (probeHold != null && request.Method == HttpMethod.Head)
				{
					Interlocked.Increment(ref _probeHeldCount);
					await probeHold.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
				}

				return new HttpResponseMessage(HttpStatusCode.NotFound);
			}

			var hold = Hold;
			if (hold != null)
			{
				Interlocked.Increment(ref _heldCount);
				await hold.Task.ConfigureAwait(false);
				throw new HttpRequestException("No such host is known.");
			}

			if (Interlocked.Decrement(ref _currentWeatherFailuresRemaining) >= 0)
			{
				throw new HttpRequestException("No such host is known.");
			}

			Interlocked.Exchange(ref _currentWeatherFailuresRemaining, 0);
			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent(CurrentWeatherJson),
			};
		}
	}
}
