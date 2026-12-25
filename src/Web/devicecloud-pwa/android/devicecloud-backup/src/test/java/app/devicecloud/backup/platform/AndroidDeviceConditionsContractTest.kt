package app.devicecloud.backup.platform

import android.content.Context
import android.content.Intent
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.net.NetworkInfo
import android.os.BatteryManager
import android.os.PowerManager
import androidx.test.core.app.ApplicationProvider
import app.devicecloud.engine.platform.ConditionState
import app.devicecloud.engine.platform.DeviceConditions
import app.devicecloud.engine.platform.contract.DeviceConditionsContract
import app.devicecloud.engine.platform.contract.DeviceConditionsHarness
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.shadows.ShadowNetworkCapabilities
import org.robolectric.shadows.ShadowNetworkInfo

internal fun app(): Context = ApplicationProvider.getApplicationContext()

/** The default network of the shadow; null [capabilities] is a network the system says nothing about. */
internal fun defaultNetwork(vararg capabilities: Int, transport: Int = NetworkCapabilities.TRANSPORT_WIFI, known: Boolean = true) {
    val manager = app().getSystemService(ConnectivityManager::class.java)
    val shadow = shadowOf(manager)
    shadow.setActiveNetworkInfo(
        ShadowNetworkInfo.newInstance(NetworkInfo.DetailedState.CONNECTED, ConnectivityManager.TYPE_WIFI, 0, true, NetworkInfo.State.CONNECTED),
    )
    val value = ShadowNetworkCapabilities.newInstance()
    shadowOf(value).addTransportType(transport)
    capabilities.forEach { shadowOf(value).addCapability(it) }
    shadow.setNetworkCapabilities(manager.activeNetwork, if (known) value else null)
}

@Suppress("DEPRECATION")
internal fun battery(plugged: Int?) {
    val intent = Intent(Intent.ACTION_BATTERY_CHANGED)
    plugged?.let { intent.putExtra(BatteryManager.EXTRA_PLUGGED, it) }
    app().sendStickyBroadcast(intent)
}

@RunWith(RobolectricTestRunner::class)
class AndroidDeviceConditionsContractTest : DeviceConditionsContract() {
    override fun newHarness(): DeviceConditionsHarness = object : DeviceConditionsHarness() {
        override val conditions: DeviceConditions = AndroidDeviceConditions(app())
        private val power get() = shadowOf(app().getSystemService(PowerManager::class.java))

        override fun setUnmeteredNetwork(state: ConditionState) = when (state) {
            ConditionState.Met -> defaultNetwork(
                NetworkCapabilities.NET_CAPABILITY_NOT_METERED,
                NetworkCapabilities.NET_CAPABILITY_VALIDATED,
            )
            ConditionState.NotMet -> defaultNetwork(
                NetworkCapabilities.NET_CAPABILITY_VALIDATED,
                transport = NetworkCapabilities.TRANSPORT_CELLULAR,
            )
            ConditionState.Unknown -> defaultNetwork(known = false)
        }

        override fun setExternalPower(state: ConditionState) = battery(
            when (state) {
                ConditionState.Met -> BatteryManager.BATTERY_PLUGGED_AC
                ConditionState.NotMet -> 0
                ConditionState.Unknown -> null
            },
        )

        override fun setBatteryOptimizationExempt(exempt: Boolean) =
            power.setIgnoringBatteryOptimizations(app().packageName, exempt)

        override fun setPowerSaveOrIdle(active: Boolean) = power.setIsPowerSaveMode(active)
    }
}
