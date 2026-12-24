package app.devicecloud.engine.platform.fakes

import app.devicecloud.engine.platform.ConditionState
import app.devicecloud.engine.platform.DeviceConditions

class FakeDeviceConditions : DeviceConditions {
    var network = ConditionState.Met
    var power = ConditionState.Met
    var batteryExempt = false
    var saveOrIdle = false

    override fun unmeteredNetwork(): ConditionState = network

    override fun externalPower(): ConditionState = power

    override fun batteryOptimizationExempt(): Boolean = batteryExempt

    override fun powerSaveOrIdle(): Boolean = saveOrIdle
}
