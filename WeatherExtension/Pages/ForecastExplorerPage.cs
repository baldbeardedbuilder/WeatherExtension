// Copyright (c) Bald Bearded Builder LLC
// Bald Bearded Builder LLC licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System.Globalization;
using BaldBeardedBuilder.WeatherExtension;
using Microsoft.CmdPal.Ext.Weather.Models;
using Microsoft.CmdPal.Ext.Weather.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace Microsoft.CmdPal.Ext.Weather.Pages;

/// <summary>
/// The forecast explorer dock flyout: a list of days with a details pane.
/// Recent PowerToys builds widen the dock flyout to fit the details pane.
/// Older builds still show the list, with each day's high and low.
/// </summary>
internal sealed partial class ForecastExplorerPage : ListPage, IDisposable
{
	private readonly GeocodingResult _location;
	private readonly IWeatherService _weatherService;
	private readonly WeatherSettingsManager _settings;
	private readonly CancellationTokenSource _cts = new();
	private readonly Lock _sync = new();

	private IListItem[]? _items;
	private WeatherData? _weather;
	private ForecastData? _forecast;
	private DateTime _itemsDate;
	private string? _requestedTemperatureUnit;
	private string? _requestedWindSpeedUnit;
	private string? _weatherTemperatureUnit;
	private string? _weatherWindSpeedUnit;
	private long _loadGeneration;
	private int _loadStarted;

	public ForecastExplorerPage(GeocodingResult location, IWeatherService weatherService, WeatherSettingsManager settings)
	{
		_location = location ?? throw new ArgumentNullException(nameof(location));
		_weatherService = weatherService ?? throw new ArgumentNullException(nameof(weatherService));
		_settings = settings ?? throw new ArgumentNullException(nameof(settings));

		Id = FormattableString.Invariant($"com.baldbeardedbuilder.cmdpal.weather.explorer.{location.Latitude:F4}_{location.Longitude:F4}");
		Name = Resources.flyout_view_explorer;
		Title = location.DisplayName;
		Icon = Icons.WeatherIcon;
		ShowDetails = true;
		_settings.Settings.SettingsChanged += OnSettingsChanged;
	}

	public override IListItem[] GetItems()
	{
		if (Interlocked.Exchange(ref _loadStarted, 1) == 0)
		{
			_ = LoadAsync();
		}

		lock (_sync)
		{
			// A band may go hours between refreshes. Rebuild from cached
			// weather when the location's date rolls over so "Today" stays right.
			if (_forecast != null)
			{
				var snapshot = CreateSnapshot(_weather, _forecast);
				if (snapshot.Now.Date != _itemsDate)
				{
					SetItems(snapshot);
				}
			}

			return _items ??
			[
				new ListItem(new NoOpCommand())
				{
					Title = Resources.loading_data,
					Icon = Icons.WeatherIcon,
				},
			];
		}
	}

	internal async Task LoadAsync()
	{
		Interlocked.Exchange(ref _loadStarted, 1);

		long generation;
		string temperatureUnit;
		string windSpeedUnit;
		lock (_sync)
		{
			generation = ++_loadGeneration;
			temperatureUnit = _settings.TemperatureUnit;
			windSpeedUnit = _settings.WindSpeedUnit;
			_requestedTemperatureUnit = temperatureUnit;
			_requestedWindSpeedUnit = windSpeedUnit;
		}

		try
		{
			var weather = await _weatherService.GetCurrentWeatherAsync(
				_location.Latitude,
				_location.Longitude,
				temperatureUnit,
				windSpeedUnit,
				_cts.Token).ConfigureAwait(false);

			var forecast = await _weatherService.GetForecastAsync(
				_location.Latitude,
				_location.Longitude,
				temperatureUnit,
				_cts.Token).ConfigureAwait(false);

			lock (_sync)
			{
				if (generation != _loadGeneration)
				{
					return;
				}

				_weather = weather;
				_forecast = forecast;
				_weatherTemperatureUnit = temperatureUnit;
				_weatherWindSpeedUnit = windSpeedUnit;
				SetItems(CreateSnapshot(weather, forecast));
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

				_items = [new ListItem(new NoOpCommand()) { Title = Resources.unavailable, Icon = Icons.WeatherIcon }];
			}

			WeatherLogger.LogToHost(
				MessageState.Error,
				$"Forecast explorer load error: {ex.Message}");
		}

		RaiseItemsChanged();
	}

	private FlyoutSnapshot CreateSnapshot(WeatherData? weather, ForecastData? forecast)
		=> FlyoutSnapshot.Create(
			_location,
			weather,
			forecast,
			null,
			_weatherTemperatureUnit ?? _settings.TemperatureUnit,
			_weatherWindSpeedUnit ?? _settings.WindSpeedUnit,
			_settings.Use24HourClock,
			DateTime.UtcNow);

	private void OnSettingsChanged(object sender, Settings args)
	{
		lock (_sync)
		{
			if (_requestedTemperatureUnit == _settings.TemperatureUnit &&
				_requestedWindSpeedUnit == _settings.WindSpeedUnit)
			{
				return;
			}
		}

		_ = LoadAsync();
	}

	private void SetItems(FlyoutSnapshot snapshot)
	{
		var items = BuildItems(snapshot);
		_items = items.Count > 0
			? items.ToArray()
			: [new ListItem(new NoOpCommand()) { Title = Resources.no_data_available, Icon = Icons.WeatherIcon }];
		_itemsDate = snapshot.Now.Date;
	}

	internal static List<IListItem> BuildItems(FlyoutSnapshot snapshot)
	{
		var items = new List<IListItem>();
		foreach (var day in snapshot.Days)
		{
			var name = DayName(day.Date, snapshot.Now);
			var condition = Icons.GetWeatherDescription(day.WeatherCode);
			var high = WeatherFormatter.Temperature(day.High, snapshot.TemperatureUnit);
			var highLow = string.Format(
				CultureInfo.CurrentCulture,
				"{0} / {1}",
				FlyoutCards.Degrees(day.High),
				FlyoutCards.Degrees(day.Low));

			var metadata = new List<IDetailsElement>
			{
				new DetailsElement { Key = Resources.high, Data = new DetailsLink(high) },
				new DetailsElement { Key = Resources.low, Data = new DetailsLink(WeatherFormatter.Temperature(day.Low, snapshot.TemperatureUnit)) },
				new DetailsElement { Key = Resources.precipitation, Data = new DetailsLink(WeatherFormatter.PrecipitationProbability(day.PrecipitationProbability)) },
			};

			if (day.Sunrise is { } sunrise)
			{
				metadata.Add(new DetailsElement { Key = Resources.flyout_sunrise, Data = new DetailsLink(FlyoutCards.Clock(sunrise, snapshot.Use24HourClock)) });
			}

			if (day.Sunset is { } sunset)
			{
				metadata.Add(new DetailsElement { Key = Resources.flyout_sunset, Data = new DetailsLink(FlyoutCards.Clock(sunset, snapshot.Use24HourClock)) });
			}

			items.Add(new ListItem(new NoOpCommand())
			{
				Title = name,
				Subtitle = condition,
				Icon = Icons.GetIconForWeatherCode(day.WeatherCode),
				Tags = [new Tag(highLow)],
				Details = new Details
				{
					Title = name,
					Body = string.Format(
						CultureInfo.CurrentCulture,
						"{0}\n\n## {1} {2}\n\n**{3}**",
						day.Date.ToString("D", CultureInfo.CurrentCulture),
						FlyoutCards.Emoji(day.WeatherCode, isNight: false),
						high,
						condition),
					Metadata = metadata.ToArray(),
				},
			});
		}

		return items;
	}

	private static string DayName(DateTime date, DateTime now)
	{
		if (date.Date == now.Date)
		{
			return Resources.today;
		}

		return date.Date == now.Date.AddDays(1)
			? Resources.tomorrow
			: date.ToString("dddd", CultureInfo.CurrentCulture);
	}

	public void Dispose()
	{
		_settings.Settings.SettingsChanged -= OnSettingsChanged;
		lock (_sync)
		{
			_loadGeneration++;
		}

		_cts.Cancel();
		_cts.Dispose();
	}
}
