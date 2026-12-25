package app.devicecloud.backup.platform

import android.content.Context
import app.devicecloud.engine.platform.ConditionState
import app.devicecloud.engine.platform.DeviceConditions

class AndroidDeviceConditions(private val context: Context) : DeviceConditions {
    override fun unmeteredNetwork(): ConditionState = ConditionState.Unknown

    override fun externalPower(): ConditionState = ConditionState.Unknown

    override fun batteryOptimizationExempt(): Boolean = false

    override fun powerSaveOrIdle(): Boolean = false
}
