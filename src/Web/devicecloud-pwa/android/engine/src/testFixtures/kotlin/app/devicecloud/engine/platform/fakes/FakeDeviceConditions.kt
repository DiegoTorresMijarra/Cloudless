package app.devicecloud.engine.platform.fakes

import app.devicecloud.engine.platform.ConditionState
import app.devicecloud.engine.platform.DeviceConditions

class FakeDeviceConditions : DeviceConditions {
    var network = ConditionState.Met
    var power = ConditionState.Met
    var batteryExempt = false
    var saveOrIdle = false

    override fun unmeteredNetwork(): ConditionState = ConditionState.Unknown

    override fun externalPower(): ConditionState = ConditionState.Unknown

    override fun batteryOptimizationExempt(): Boolean = false

    override fun powerSaveOrIdle(): Boolean = false
}
