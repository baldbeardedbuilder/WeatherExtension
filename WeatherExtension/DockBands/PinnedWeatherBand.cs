// Copyright (c) Bald Bearded Builder LLC
// Bald Bearded Builder LLC licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using BaldBeardedBuilder.WeatherExtension;
using Microsoft.CmdPal.Ext.Weather.Models;
using Microsoft.CmdPal.Ext.Weather.Pages;
using Microsoft.CmdPal.Ext.Weather.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;
using Microsoft.Win32;
using System.Globalization;
using Timer = System.Timers.Timer;

namespace Microsoft.CmdPal.Ext.Weather.DockBands;

internal sealed partial class PinnedWeatherBand : ListItem, IDisposable
{
	private readonly GeocodingResult _location;
	private readonly OpenMeteoService _weatherService;
	private readonly WeatherSettingsManager _settings;
	private readonly WeatherBandCard _contentPage;
	private readonly ForecastExplorerPage _explorerPage;
	private readonly Timer _updateTimer;
	private readonly NetworkConnectivityMonitor? _connectivityMonitor;
	private readonly Lock _refreshSync = new();
	private CancellationTokenSource _cts = new();
	private CancellationTokenSource? _reconnectCts;
	private bool _isDisposed;
	private int _isUpdating;
	private int _reconnectVersion;
	private int _handledReconnectVersion;
	private volatile bool _needsRetry = true;

	internal bool IsDisposed => _isDisposed;

	internal ICommandItem? DockItem { get; set; }

	// Windows can report internet access a moment before DNS or the weather
	// API is reachable, so a reconnect gets a couple of quick follow-up tries.
	internal TimeSpan[] ReconnectRetryDelays { get; set; } = [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];

	public PinnedWeatherBand(
		GeocodingResult location,
		OpenMeteoService weatherService,
		WeatherSettingsManager settings,
		WeatherBandCard contentPage,
		NetworkConnectivityMonitor? connectivityMonitor = null)
	{
		_location = location ?? throw new ArgumentNullException(nameof(location));
		_weatherService = weatherService ?? throw new ArgumentNullException(nameof(weatherService));
		_settings = settings ?? throw new ArgumentNullException(nameof(settings));
		_contentPage = contentPage ?? throw new ArgumentNullException(nameof(contentPage));
		_explorerPage = new ForecastExplorerPage(_location, _weatherService, _settings);

		SelectFlyoutPage();
		Icon = Icons.WeatherIcon;
		Title = Resources.dock_band_loading;
		Subtitle = _location.DisplayName;

		var intervalMs = _settings.UpdateIntervalMinutes * 60 * 1000;
		_updateTimer = new Timer(intervalMs);
		_updateTimer.Elapsed += OnTimerElapsed;
		_updateTimer.Start();

		_settings.Settings.SettingsChanged += OnSettingsChanged;
		SystemEvents.PowerModeChanged += OnPowerModeChanged;

		_connectivityMonitor = connectivityMonitor;
		if (_connectivityMonitor != null)
		{
			_connectivityMonitor.InternetRestored += OnInternetRestored;
		}

		_ = UpdateWeatherAsync();
	}

	private async void OnTimerElapsed(object? sender, System.Timers.ElapsedEventArgs e)
	{
		// async void on a Timer.Elapsed handler is unavoidable, but we must
		// not let exceptions bubble — the timer thread would crash the
		// extension host. Funnel everything into UpdateWeatherAsync's own
		// try/catch and log anything that still escapes.
		try
		{
			await UpdateWeatherAsync().ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			WeatherLogger.LogToHost(
				MessageState.Error,
				$"Pinned band timer tick failed: {ex.Message}");
		}
	}

	private async void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
	{
		if (e.Mode != PowerModes.Resume || _isDisposed)
		{
			return;
		}

		try
		{
			await RefreshNowAsync().ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			WeatherLogger.LogToHost(
				MessageState.Error,
				$"Pinned band resume refresh failed: {ex.Message}");
		}
	}

	private async void OnInternetRestored(object? sender, EventArgs e)
	{
		try
		{
			await RefreshAfterReconnectAsync().ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			WeatherLogger.LogToHost(
				MessageState.Error,
				$"Pinned band reconnect refresh failed: {ex.Message}");
		}
	}

	internal Task RefreshAfterReconnectAsync()
	{
		// Bump the version first so an update that started before the
		// reconnect and then fails knows it has to start the retries itself.
		var version = Interlocked.Increment(ref _reconnectVersion);
		return RunReconnectRetriesAsync(version, onlyIfUnclaimed: false);
	}

	private async void StartMissedReconnectRetries(int version)
	{
		try
		{
			await RunReconnectRetriesAsync(version, onlyIfUnclaimed: true).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			WeatherLogger.LogToHost(
				MessageState.Error,
				$"Pinned band reconnect refresh failed: {ex.Message}");
		}
	}

	private async Task RunReconnectRetriesAsync(int version, bool onlyIfUnclaimed)
	{
		// A band showing good weather keeps it until its normal refresh.
		if (_isDisposed || !_needsRetry)
		{
			return;
		}

		var retryCts = new CancellationTokenSource();
		var retryToken = retryCts.Token;
		lock (_refreshSync)
		{
			// Each restoration starts at most one retry loop, so a late update
			// can't restart retries (and cancel the loop's request) for a
			// reconnect that's already being handled.
			if (_isDisposed || (onlyIfUnclaimed && _handledReconnectVersion == version))
			{
				retryCts.Dispose();
				return;
			}

			_handledReconnectVersion = version;
			CancelAndDispose(_reconnectCts);
			_reconnectCts = retryCts;
		}

		try
		{
			for (var attempt = 0; ; attempt++)
			{
				// Another refresh may have fixed the band while we waited.
				if (_isDisposed || !_needsRetry || !await RefreshNowAsync(retryToken).ConfigureAwait(false))
				{
					return;
				}

				var delays = ReconnectRetryDelays;
				if (_isDisposed || !_needsRetry || attempt >= delays.Length)
				{
					return;
				}

				await Task.Delay(delays[attempt], retryToken).ConfigureAwait(false);
			}
		}
		catch (OperationCanceledException)
		{
			// A newer reconnect or Dispose took over.
		}
		finally
		{
			lock (_refreshSync)
			{
				if (_reconnectCts == retryCts)
				{
					_reconnectCts = null;
					retryCts.Dispose();
				}
			}
		}
	}

	/// <summary>
	/// Starts a fresh update, cancelling whatever is in flight. Returns false
	/// without touching the current request when <paramref name="owner"/> has
	/// been superseded, so an obsolete reconnect retry can't cancel newer work.
	/// </summary>
	private async Task<bool> RefreshNowAsync(CancellationToken owner = default)
	{
		lock (_refreshSync)
		{
			if (_isDisposed || owner.IsCancellationRequested)
			{
				return false;
			}

			// Cancel any in-flight request that may be stuck on the old network
			// or from before sleep, and use a fresh token for this update.
			CancelAndDispose(_cts);
			_cts = new CancellationTokenSource();

			// Clear the re-entrancy guard in case the previous request is
			// still holding it (its catch/finally will run on the cancelled
			// token path, but a race is possible).
			Interlocked.Exchange(ref _isUpdating, 0);

			// Restart the timer so the next tick is a full interval away
			// from this fresh update rather than firing immediately after.
			_updateTimer.Stop();
			_updateTimer.Start();
		}

		await UpdateWeatherAsync().ConfigureAwait(false);
		return true;
	}

	private static void CancelAndDispose(CancellationTokenSource? cts)
	{
		if (cts == null)
		{
			return;
		}

		try
		{
			cts.Cancel();
		}
		catch (ObjectDisposedException)
		{
		}

		cts.Dispose();
	}

	private async Task UpdateWeatherAsync()
	{
		// Claim the guard and capture this update's own request together.
		// RefreshNowAsync swaps _cts and clears the guard under the same lock
		// when it supersedes us, so two updates can never share one request,
		// and a superseded update must not write to the band, clear the
		// newer update's guard, or start reconnect retries.
		CancellationTokenSource updateCts;
		CancellationToken token;
		lock (_refreshSync)
		{
			if (_isDisposed || Interlocked.CompareExchange(ref _isUpdating, 1, 0) != 0)
			{
				return;
			}

			updateCts = _cts;
			token = updateCts.Token;
		}

		var reconnectVersion = Volatile.Read(ref _reconnectVersion);
		var failed = false;

		try
		{
			var weather = await _weatherService.GetCurrentWeatherAsync(
				_location.Latitude,
				_location.Longitude,
				_settings.TemperatureUnit,
				_settings.WindSpeedUnit,
				token).ConfigureAwait(false);

			// After every await we may have been disposed or superseded. Bail
			// early so we don't write back to ListItem properties on a stale
			// band — or over the newer update's result.
			if (_isDisposed || IsSuperseded(updateCts))
			{
				return;
			}

			if (weather?.Current != null)
			{
				_needsRetry = false;
				var tempUnit = _settings.TemperatureUnit;
				var current = weather.Current;
				var condition = Icons.GetWeatherDescription(current.WeatherCode);
				Title = string.Format(
					CultureInfo.CurrentCulture,
					"{0} {1}",
					WeatherFormatter.Temperature(current.Temperature, tempUnit),
					condition);
				Icon = Icons.GetIconForWeatherCode(current.WeatherCode, isNight: current.IsDay == 0);

				if (DockItem is CommandItem dockCommandItem)
				{
					dockCommandItem.Icon = Icon;
				}

				if (_settings.DockBandSubtitle == "highlow")
				{
					var forecast = await _weatherService.GetForecastAsync(
						_location.Latitude,
						_location.Longitude,
						tempUnit,
						token).ConfigureAwait(false);

					if (_isDisposed || IsSuperseded(updateCts))
					{
						return;
					}

					if (forecast?.Daily?.TemperatureMax?.Count > 0 &&
						forecast.Daily.TemperatureMin?.Count > 0)
					{
						var high = forecast.Daily.TemperatureMax[0];
						var low = forecast.Daily.TemperatureMin[0];
						Subtitle = string.Format(
							CultureInfo.CurrentCulture,
							"{0} {1}  {2} {3}",
							Resources.high,
							WeatherFormatter.Temperature(high, tempUnit),
							Resources.low,
							WeatherFormatter.Temperature(low, tempUnit));
					}
					else
					{
						Subtitle = _location.DisplayName;
					}
				}
				else
				{
					Subtitle = _location.DisplayName;
				}
			}
			else
			{
				_needsRetry = true;
				failed = true;
				Title = "--";
				Subtitle = $"{_location.DisplayName} — {Resources.weather_service_error}";
			}

			// Refresh the expanded content page to stay in sync with the band
			if (!_isDisposed)
			{
				await _contentPage.LoadWeatherDataAsync().ConfigureAwait(false);
			}

			if (!_isDisposed && Command == _explorerPage)
			{
				await _explorerPage.LoadAsync().ConfigureAwait(false);
			}
		}
		catch (OperationCanceledException)
		{
			// Dispose or a overlapping refresh cancelled this run — avoid leaving
			// the dock chip stuck on the loading sentinel.
			if (!_isDisposed && Title == Resources.dock_band_loading)
			{
				Title = "--";
				Subtitle = _location.DisplayName;
			}
		}
		catch (HttpRequestException ex)
		{
			if (_isDisposed || IsSuperseded(updateCts))
			{
				return;
			}

			_needsRetry = true;
			failed = true;
			WeatherLogger.LogToHost(
				MessageState.Error,
				$"Pinned band weather network error: {ex.Message}");

			if (Title == Resources.dock_band_loading)
			{
				Title = "--";
				Subtitle = $"{_location.DisplayName} — {Resources.network_error}";
			}
		}
		catch (Exception ex)
		{
			if (_isDisposed || IsSuperseded(updateCts))
			{
				return;
			}

			_needsRetry = true;
			failed = true;
			WeatherLogger.LogToHost(
				MessageState.Error,
				$"Pinned band weather update error: {ex.Message}");

			if (Title == Resources.dock_band_loading)
			{
				Title = "--";
				Subtitle = $"{_location.DisplayName} — {Resources.unavailable}";
			}
		}
		finally
		{
			// A superseded update leaves the guard to the newer update that
			// replaced it, so it can't open the door to an overlapping refresh.
			// Check and release under the lock so a refresh can't swap in a
			// new request between the two.
			bool superseded;
			lock (_refreshSync)
			{
				superseded = IsSuperseded(updateCts);
				if (!superseded)
				{
					Interlocked.Exchange(ref _isUpdating, 0);
				}
			}

			// The internet came back while this update was in flight, so the
			// reconnect skipped retrying. Pick it up now that this one failed.
			var currentVersion = Volatile.Read(ref _reconnectVersion);
			if (failed && !superseded && !_isDisposed && currentVersion != reconnectVersion)
			{
				StartMissedReconnectRetries(currentVersion);
			}
		}
	}

	private bool IsSuperseded(CancellationTokenSource updateCts)
		=> !ReferenceEquals(Volatile.Read(ref _cts), updateCts);

	private async void OnSettingsChanged(object sender, Settings args)
	{
		if (_isDisposed)
		{
			return;
		}

		try
		{
			SelectFlyoutPage();
			await UpdateWeatherAsync().ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			WeatherLogger.LogToHost(
				MessageState.Error,
				$"Pinned band settings refresh failed: {ex.Message}");
		}
	}

	/// <summary>
	/// The forecast explorer is a list page; every other view is a card.
	/// </summary>
	private void SelectFlyoutPage()
	{
		ICommand page = _settings.FlyoutView == DockFlyoutView.Explorer ? _explorerPage : _contentPage;
		if (Command != page)
		{
			Command = page;
		}
	}

	public void Dispose()
	{
		if (_isDisposed)
		{
			return;
		}

		// Order matters: stop new triggers (timer + event) before signalling
		// in-flight work to cancel, then dispose the cancellation source and
		// the inner content page so its own subscriptions get released too.
		// Taking the refresh lock means no reconnect retry can swap in a new
		// request or restart the timer once we're tearing down.
		lock (_refreshSync)
		{
			if (_isDisposed)
			{
				return;
			}

			_isDisposed = true;
			CancelAndDispose(_reconnectCts);
			_reconnectCts = null;
		}

		SystemEvents.PowerModeChanged -= OnPowerModeChanged;
		if (_connectivityMonitor != null)
		{
			_connectivityMonitor.InternetRestored -= OnInternetRestored;
		}

		_settings.Settings.SettingsChanged -= OnSettingsChanged;
		_updateTimer.Elapsed -= OnTimerElapsed;
		_updateTimer.Stop();
		_updateTimer.Dispose();

		try
		{
			_cts.Cancel();
		}
		catch (ObjectDisposedException)
		{
			// Already disposed elsewhere; nothing to do.
		}

		_cts.Dispose();
		_contentPage.Dispose();
		_explorerPage.Dispose();
	}
}
