// Copyright (c) Bald Bearded Builder LLC
// Bald Bearded Builder LLC licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using BaldBeardedBuilder.WeatherExtension;

namespace Microsoft.CmdPal.Ext.Weather.Models;

/// <summary>
/// What a pinned weather band shows when you open it from the dock.
/// </summary>
internal enum DockFlyoutView
{
	Overview,
	Glance,
	NextHours,
	DailyOutlook,
	Daylight,
	Explorer,
}

internal static class DockFlyoutViews
{
	public static IReadOnlyList<DockFlyoutView> All { get; } = Array.AsReadOnly<DockFlyoutView>(
		[
			DockFlyoutView.Overview,
			DockFlyoutView.Glance,
			DockFlyoutView.NextHours,
			DockFlyoutView.DailyOutlook,
			DockFlyoutView.Daylight,
			DockFlyoutView.Explorer,
		]);

	public static string ToSettingValue(DockFlyoutView view) => view switch
	{
		DockFlyoutView.Glance => "glance",
		DockFlyoutView.NextHours => "nexthours",
		DockFlyoutView.DailyOutlook => "daily",
		DockFlyoutView.Daylight => "daylight",
		DockFlyoutView.Explorer => "explorer",
		_ => "overview",
	};

	public static DockFlyoutView FromSettingValue(string? value)
	{
		foreach (var view in All)
		{
			if (string.Equals(ToSettingValue(view), value, StringComparison.OrdinalIgnoreCase))
			{
				return view;
			}
		}

		return DockFlyoutView.Overview;
	}

	public static string Title(DockFlyoutView view) => view switch
	{
		DockFlyoutView.Glance => Resources.flyout_view_glance,
		DockFlyoutView.NextHours => Resources.flyout_view_next_hours,
		DockFlyoutView.DailyOutlook => Resources.flyout_view_daily,
		DockFlyoutView.Daylight => Resources.flyout_view_daylight,
		DockFlyoutView.Explorer => Resources.flyout_view_explorer,
		_ => Resources.flyout_view_overview,
	};

	public static string Description(DockFlyoutView view) => view switch
	{
		DockFlyoutView.Glance => Resources.flyout_view_glance_description,
		DockFlyoutView.NextHours => Resources.flyout_view_next_hours_description,
		DockFlyoutView.DailyOutlook => Resources.flyout_view_daily_description,
		DockFlyoutView.Daylight => Resources.flyout_view_daylight_description,
		DockFlyoutView.Explorer => Resources.flyout_view_explorer_description,
		_ => Resources.flyout_view_overview_description,
	};
}
