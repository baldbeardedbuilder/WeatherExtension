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
/// Lets you pick what a pinned weather band shows when you open it. The
/// same choice is in the extension's settings.
/// </summary>
internal sealed partial class ChooseFlyoutViewPage : ListPage, IDisposable
{
	private readonly WeatherSettingsManager _settings;

	public ChooseFlyoutViewPage(WeatherSettingsManager settings)
	{
		_settings = settings ?? throw new ArgumentNullException(nameof(settings));

		Id = "com.baldbeardedbuilder.cmdpal.weather.chooseFlyoutView";
		Name = Resources.command_choose_flyout_view;
		Title = Resources.command_choose_flyout_view;
		Icon = new IconInfo("\uE8A9");

		_settings.Settings.SettingsChanged += OnSettingsChanged;
	}

	public override IListItem[] GetItems()
	{
		var current = _settings.FlyoutView;
		return DockFlyoutViews.All
			.Select(view => (IListItem)new ListItem(new SelectFlyoutViewCommand(_settings, view))
			{
				Title = DockFlyoutViews.Title(view),
				Subtitle = DockFlyoutViews.Description(view),
				Icon = new IconInfo(ViewIcon(view)),
				Tags = view == current ? [new Tag(Resources.flyout_view_current_tag)] : [],
			})
			.ToArray();
	}

	private static string ViewIcon(DockFlyoutView view) => view switch
	{
		DockFlyoutView.Glance => "🌡️",
		DockFlyoutView.NextHours => "🕒",
		DockFlyoutView.DailyOutlook => "📅",
		DockFlyoutView.Daylight => "🌅",
		DockFlyoutView.Explorer => "🔎",
		_ => "🌤️",
	};

	private void OnSettingsChanged(object sender, Settings args) => RaiseItemsChanged();

	public void Dispose() => _settings.Settings.SettingsChanged -= OnSettingsChanged;
}

internal sealed partial class SelectFlyoutViewCommand : InvokableCommand
{
	private readonly WeatherSettingsManager _settings;
	private readonly DockFlyoutView _view;

	public SelectFlyoutViewCommand(WeatherSettingsManager settings, DockFlyoutView view)
	{
		_settings = settings;
		_view = view;
		Name = DockFlyoutViews.Title(view);
	}

	public override ICommandResult Invoke()
	{
		try
		{
			_settings.SetFlyoutView(_view);
		}
		catch (Exception ex)
		{
			WeatherLogger.LogToHost(
				MessageState.Error,
				$"Saving the flyout view failed: {ex.Message}");
			return CommandResult.ShowToast(new ToastArgs { Message = Resources.flyout_view_save_failed, Result = CommandResult.KeepOpen() });
		}

		return CommandResult.ShowToast(new ToastArgs
		{
			Message = FlyoutCards.Format(Resources.flyout_view_changed, DockFlyoutViews.Title(_view)),
			Result = CommandResult.Dismiss(),
		});
	}
}
