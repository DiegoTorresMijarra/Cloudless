package app.devicecloud.backup.platform

import android.net.NetworkCapabilities
import android.net.NetworkRequest

/**
 * The only place that says what network a run waits for (app-android.md §7.2). The server is at home: a Wi-Fi
 * without internet, or a VPN, serves, so neither `INTERNET`, `VALIDATED` nor `NOT_VPN` is asked for.
 */
internal fun serverNetwork(unmeteredOnly: Boolean): NetworkRequest {
    val request = NetworkRequest.Builder().removeCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
    if (unmeteredOnly) request.addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_METERED)
    return request.build()
}
