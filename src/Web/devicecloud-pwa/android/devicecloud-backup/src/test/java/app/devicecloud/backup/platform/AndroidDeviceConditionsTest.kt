package app.devicecloud.backup.platform

import android.content.Context
import android.content.ContextWrapper
import android.net.ConnectivityManager
import android.net.NetworkCapabilities.NET_CAPABILITY_NOT_METERED
import android.net.NetworkCapabilities.NET_CAPABILITY_VALIDATED
import android.net.NetworkCapabilities.TRANSPORT_VPN
import android.os.BatteryManager
import android.os.PowerManager
import app.devicecloud.engine.platform.ConditionState
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf

@RunWith(RobolectricTestRunner::class)
class AndroidDeviceConditionsTest {
    private val conditions = AndroidDeviceConditions(app())

    @Test
    fun aLanWithoutInternetIsUnmeteredWhenTheSystemDoesNotMeterIt() {
        defaultNetwork(NET_CAPABILITY_NOT_METERED)

        assertEquals(ConditionState.Met, conditions.unmeteredNetwork())
    }

    @Test
    fun aVpnFollowsItsOwnMetering() {
        defaultNetwork(NET_CAPABILITY_VALIDATED, transport = TRANSPORT_VPN)
        val metered = conditions.unmeteredNetwork()
        defaultNetwork(NET_CAPABILITY_VALIDATED, NET_CAPABILITY_NOT_METERED, transport = TRANSPORT_VPN)

        assertEquals(listOf(ConditionState.NotMet, ConditionState.Met), listOf(metered, conditions.unmeteredNetwork()))
    }

    @Test
    fun noNetworkIsNotUnmetered() {
        shadowOf(app().getSystemService(ConnectivityManager::class.java)).setActiveNetworkInfo(null)

        assertEquals(ConditionState.NotMet, conditions.unmeteredNetwork())
    }

    @Test
    fun anyKindOfPluggingIsExternalPower() {
        val plugs = listOf(
            BatteryManager.BATTERY_PLUGGED_AC,
            BatteryManager.BATTERY_PLUGGED_USB,
            BatteryManager.BATTERY_PLUGGED_WIRELESS,
            BatteryManager.BATTERY_PLUGGED_DOCK,
        )

        assertEquals(
            List(plugs.size) { ConditionState.Met },
            plugs.map { battery(it); conditions.externalPower() },
        )
    }

    @Test
    fun dozeCountsAsPowerSaveOrIdle() {
        shadowOf(app().getSystemService(PowerManager::class.java)).setIsDeviceIdleMode(true)

        assertEquals(true, conditions.powerSaveOrIdle())
    }

    @Test
    fun aSystemThatFailsToAnswerNeverBlocksNorThrows() {
        val broken = AndroidDeviceConditions(object : ContextWrapper(app()) {
            override fun getApplicationContext(): Context = this

            override fun getSystemService(name: String): Any = throw SecurityException("Injected")

            override fun registerReceiver(
                receiver: android.content.BroadcastReceiver?,
                filter: android.content.IntentFilter?,
            ): android.content.Intent = throw SecurityException("Injected")
        })

        assertEquals(
            listOf(ConditionState.Unknown, ConditionState.Unknown, false, false),
            listOf(
                broken.unmeteredNetwork(),
                broken.externalPower(),
                broken.batteryOptimizationExempt(),
                broken.powerSaveOrIdle(),
            ),
        )
    }
}
