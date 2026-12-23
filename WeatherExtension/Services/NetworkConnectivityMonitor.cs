// Copyright (c) Bald Bearded Builder LLC
// Bald Bearded Builder LLC licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using BaldBeardedBuilder.WeatherExtension;
using Microsoft.CommandPalette.Extensions;
using Windows.Networking.Connectivity;

namespace Microsoft.CmdPal.Ext.Weather.Services;

/// <summary>
/// Raises <see cref="InternetRestored"/> when Windows reports that the PC has
/// internet access again after being offline.
/// </summary>
internal sealed partial class NetworkConnectivityMonitor : IDisposable
{
	private readonly Lock _sync = new();
	private readonly bool _isListening;
	private bool _hasInternet;
	private bool _isDisposed;

	public event EventHandler? InternetRestored;

	public NetworkConnectivityMonitor()
		: this(listenForNetworkChanges: true)
	{
	}

	internal NetworkConnectivityMonitor(bool listenForNetworkChanges, bool hasInternet = false)
	{
		if (!listenForNetworkChanges)
		{
			_hasInternet = hasInternet;
			return;
		}

		_hasInternet = HasInternetAccess();

		try
		{
			NetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged;
			_isListening = true;
		}
		catch (Exception ex)
		{
			WeatherLogger.LogToHost(
				MessageState.Warning,
				$"Network change monitoring unavailable: {ex.Message}");
		}
	}

	internal void UpdateInternetState(bool hasInternet)
	{
		bool restored;
		lock (_sync)
		{
			if (_isDisposed)
			{
				return;
			}

			restored = hasInternet && !_hasInternet;
			_hasInternet = hasInternet;
		}

		if (restored)
		{
			InternetRestored?.Invoke(this, EventArgs.Empty);
		}
	}

	private void OnNetworkStatusChanged(object sender)
	{
		try
		{
			UpdateInternetState(HasInternetAccess());
		}
		catch (Exception ex)
		{
			WeatherLogger.LogToHost(
				MessageState.Error,
				$"Network change handling failed: {ex.Message}");
		}
	}

	private static bool HasInternetAccess()
	{
		try
		{
			return NetworkInformation.GetInternetConnectionProfile()?.GetNetworkConnectivityLevel()
				== NetworkConnectivityLevel.InternetAccess;
		}
		catch (Exception ex)
		{
			WeatherLogger.LogToHost(
				MessageState.Warning,
				$"Network status check failed: {ex.Message}");
			return false;
		}
	}

	public void Dispose()
	{
		lock (_sync)
		{
			if (_isDisposed)
			{
				return;
			}

			_isDisposed = true;
		}

		if (_isListening)
		{
			NetworkInformation.NetworkStatusChanged -= OnNetworkStatusChanged;
		}
	}
}
