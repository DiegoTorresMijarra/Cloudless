package app.devicecloud.backup.platform

import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.os.BatteryManager
import android.os.PowerManager
import app.devicecloud.engine.platform.ConditionState
import app.devicecloud.engine.platform.DeviceConditions

/** Read on every call (§7.2). A system that fails to answer never blocks the copies nor breaks them. */
class AndroidDeviceConditions(private val context: Context) : DeviceConditions {
    /**
     * The default network. A network that was not validated is not reported as unmetered. A VPN is taken at
     * its own word: Android marks it metered when any network below it is, or when the VPN does not say.
     */
    override fun unmeteredNetwork(): ConditionState = read(ConditionState.Unknown) {
        val manager = context.getSystemService(ConnectivityManager::class.java) ?: return@read ConditionState.Unknown
        val network = manager.activeNetwork ?: return@read ConditionState.NotMet
        val capabilities = manager.getNetworkCapabilities(network) ?: return@read ConditionState.Unknown
        stateOf(
            capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_METERED) &&
                capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED),
        )
    }

    /** From the sticky broadcast: a null receiver registers nothing that could leak. */
    override fun externalPower(): ConditionState = read(ConditionState.Unknown) {
        val battery = context.registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
        val plugged = battery?.getIntExtra(BatteryManager.EXTRA_PLUGGED, -1) ?: -1
        if (plugged < 0) ConditionState.Unknown else stateOf(plugged != 0)
    }

    override fun batteryOptimizationExempt(): Boolean = read(false) {
        power()?.isIgnoringBatteryOptimizations(context.packageName) == true
    }

    override fun powerSaveOrIdle(): Boolean = read(false) {
        power()?.let { it.isDeviceIdleMode || it.isPowerSaveMode } == true
    }

    private fun power() = context.getSystemService(PowerManager::class.java)

    private fun stateOf(met: Boolean) = if (met) ConditionState.Met else ConditionState.NotMet

    private inline fun <T> read(unknown: T, datum: () -> T): T = try {
        datum()
    } catch (_: RuntimeException) {
        unknown
    }
}
