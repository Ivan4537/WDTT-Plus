package com.wdtt.plus;

import android.content.Context;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.VpnService;
import android.os.UserManager;

/** One initial acquisition for an explicitly enabled boot start, never passive recovery. */
public final class BootVpnPreparation {
    public enum Result { READY, LOCKED, OTHER_VPN, PERMISSION_REQUIRED }

    private BootVpnPreparation() {}

    public static Result prepare(Context context) {
        final UserManager users = context.getSystemService(UserManager.class);
        if (users == null || !users.isUserUnlocked()) return Result.LOCKED;

        final ConnectivityManager connectivity = context.getSystemService(ConnectivityManager.class);
        if (connectivity == null) return Result.OTHER_VPN;
        // The default network alone misses a VPN which excludes this application.
        for (Network network : connectivity.getAllNetworks()) {
            final NetworkCapabilities capabilities = connectivity.getNetworkCapabilities(network);
            if (capabilities != null && capabilities.hasTransport(NetworkCapabilities.TRANSPORT_VPN)) {
                return Result.OTHER_VPN;
            }
        }
        return VpnService.prepare(context) == null ? Result.READY : Result.PERMISSION_REQUIRED;
    }
}
