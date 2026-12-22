// Copyright (c) Bald Bearded Builder LLC
// Bald Bearded Builder LLC licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using BaldBeardedBuilder.WeatherExtension;
using Microsoft.CmdPal.Ext.Weather.Models;
using Microsoft.CmdPal.Ext.Weather.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace Microsoft.CmdPal.Ext.Weather.Pages;

/// <summary>
/// The card a pinned weather band opens in the dock. It shows whichever
/// <see cref="DockFlyoutView"/> the user picked.
/// </summary>
internal sealed partial class WeatherBandCard : ContentPage, IDisposable
{
	private readonly OpenMeteoService _weatherService;
	private readonly IGeocodingService _geocodingService;
	private readonly WeatherSettingsManager _settings;
	private readonly FavoritesManager? _favoritesManager;
	private readonly CancellationTokenSource _cts = new();
	private readonly GeocodingResult? _fixedLocation;
	private readonly Lock _sync = new();
	private readonly Lock _renderSync = new();

	private FormContent _weatherForm = new();
	private GeocodingResult? _location;
	private WeatherData? _weather;
	private ForecastData? _forecast;
	private HourlyForecastData? _hourly;
	private string? _weatherTemperatureUnit;
	private string? _weatherWindSpeedUnit;
	private long _loadGeneration;
	private string? _messageTitle = Resources.loading;
	private string? _message = Resources.loading_data;

	public WeatherBandCard(
		OpenMeteoService weatherService,
		IGeocodingService geocodingService,
		WeatherSettingsManager settings,
		FavoritesManager? favoritesManager = null,
		GeocodingResult? fixedLocation = null)
	{
		_weatherService = weatherService ?? throw new ArgumentNullException(nameof(weatherService));
		_geocodingService = geocodingService ?? throw new ArgumentNullException(nameof(geocodingService));
		_settings = settings ?? throw new ArgumentNullException(nameof(settings));
		_favoritesManager = favoritesManager;
		_fixedLocation = fixedLocation;

		Id = "com.baldbeardedbuilder.cmdpal.weather.card";
		Name = Resources.plugin_name;
		Title = Resources.plugin_name;
		Icon = Icons.WeatherIcon;

		Render();

		_settings.Settings.SettingsChanged += OnSettingsChanged;
		if (_favoritesManager != null)
		{
			_favoritesManager.FavoritesChanged += OnFavoritesChanged;
		}

		_ = LoadWeatherDataAsync();
	}

	/// <summary>
	/// The host asks for content each time the flyout opens, so rebuild the
	/// card from cached weather with the current time. That keeps countdowns
	/// and the next few hours fresh between network refreshes.
	/// </summary>
	public override IContent[] GetContent()
	{
		Render();
		lock (_sync)
		{
			return [_weatherForm];
		}
	}

	internal async Task LoadWeatherDataAsync()
	{
		long generation;
		string temperatureUnit;
		string windSpeedUnit;
		lock (_sync)
		{
			generation = ++_loadGeneration;
			temperatureUnit = _settings.TemperatureUnit;
			windSpeedUnit = _settings.WindSpeedUnit;
		}

		try
		{
			GeocodingResult location;

			if (_fixedLocation != null)
			{
				location = _fixedLocation;
			}
			else if (_favoritesManager != null)
			{
				var favorites = _favoritesManager.GetFavorites();
				if (favorites.Count == 0)
				{
					ShowMessage(generation, Resources.plugin_name, Resources.no_favorites_hint);
					return;
				}

				location = favorites[0].ToGeocodingResult();
			}
			else
			{
				ShowMessage(generation, Resources.plugin_name, Resources.location_not_found);
				return;
			}

			var weather = await _weatherService.GetCurrentWeatherAsync(
				location.Latitude,
				location.Longitude,
				temperatureUnit,
				windSpeedUnit,
				_cts.Token);

			var forecast = await _weatherService.GetForecastAsync(
				location.Latitude,
				location.Longitude,
				temperatureUnit,
				_cts.Token);

			var hourly = await _weatherService.GetHourlyForecastAsync(
				location.Latitude,
				location.Longitude,
				temperatureUnit,
				windSpeedUnit,
				_cts.Token);

			lock (_sync)
			{
				if (generation != _loadGeneration)
				{
					return;
				}

				_location = location;
				_weather = weather;
				_forecast = forecast;
				_hourly = hourly;
				_weatherTemperatureUnit = temperatureUnit;
				_weatherWindSpeedUnit = windSpeedUnit;
				_messageTitle = null;
				_message = null;
			}

			if (Render())
			{
				RaiseItemsChanged();
			}
		}
		catch (OperationCanceledException)
		{
			return;
		}
		catch (Exception ex)
		{
			lock (_sync)
			{
				if (generation != _loadGeneration)
				{
					return;
				}
			}

			WeatherLogger.LogToHost(
				MessageState.Error,
				$"Content page weather load error: {ex.Message}");

			ShowMessage(generation, _fixedLocation?.DisplayName ?? Resources.plugin_name, Resources.unavailable);
		}
	}

	/// <summary>
	/// Builds what the flyout shows right now. The forecast explorer is its
	/// own list page, so this card shows the overview when that's selected.
	/// </summary>
	internal FlyoutSnapshot? CreateSnapshot(DateTime utcNow)
	{
		lock (_sync)
		{
			if (_location == null)
			{
				return null;
			}

			return FlyoutSnapshot.Create(
				_location,
				_weather,
				_forecast,
				_hourly,
				_weatherTemperatureUnit ?? _settings.TemperatureUnit,
				_weatherWindSpeedUnit ?? _settings.WindSpeedUnit,
				_settings.Use24HourClock,
				utcNow);
		}
	}

	private void ShowMessage(long generation, string title, string message)
	{
		lock (_sync)
		{
			if (generation != _loadGeneration)
			{
				return;
			}

			_messageTitle = title;
			_message = message;
		}

		if (Render())
		{
			RaiseItemsChanged();
		}
	}

	/// <summary>
	/// Updates the form. Returns true when the layout changed and the host
	/// needs to fetch a new form. Renders are serialized so a slow render
	/// from older inputs can't overwrite a newer one.
	/// </summary>
	private bool Render()
	{
		lock (_renderSync)
		{
			return RenderCore();
		}
	}

	private bool RenderCore()
	{
		(string Template, string Data) card;
		try
		{
			string? title;
			string? message;
			lock (_sync)
			{
				title = _messageTitle;
				message = _message;
			}

			var snapshot = message == null ? CreateSnapshot(DateTime.UtcNow) : null;
			card = snapshot == null
				? FlyoutCards.Message(title ?? Resources.plugin_name, message ?? Resources.loading_data)
				: FlyoutCards.Build(_settings.FlyoutView, snapshot);
		}
		catch (Exception ex)
		{
			WeatherLogger.LogToHost(
				MessageState.Error,
				$"Dock flyout render error: {ex.Message}");
			card = FlyoutCards.Message(Resources.plugin_name, Resources.unavailable);
		}

		lock (_sync)
		{
			// Swapping the whole form keeps the host from ever pairing one
			// view's template with another view's data mid-update.
			if (_weatherForm.TemplateJson != card.Template)
			{
				_weatherForm = new FormContent { TemplateJson = card.Template, DataJson = card.Data };
				return true;
			}

			if (_weatherForm.DataJson != card.Data)
			{
				_weatherForm.DataJson = card.Data;
			}

			return false;
		}
	}

	private async void OnFavoritesChanged(object? sender, EventArgs e)
	{
		if (_fixedLocation == null)
		{
			await LoadWeatherDataAsync();
		}
	}

	private async void OnSettingsChanged(object sender, Settings args)
	{
		await LoadWeatherDataAsync();
	}

	public void Dispose()
	{
		lock (_sync)
		{
			_loadGeneration++;
		}

		_settings.Settings.SettingsChanged -= OnSettingsChanged;
		if (_favoritesManager != null)
		{
			_favoritesManager.FavoritesChanged -= OnFavoritesChanged;
		}

		_cts?.Cancel();
		_cts?.Dispose();
	}
}
