package app.devicecloud.engine.platform.contract

import app.devicecloud.engine.platform.ConditionState
import app.devicecloud.engine.platform.DeviceConditions
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test

enum class ConditionsCapability { UnknownState, ChangeNetwork, ChangePower, ChangeBatteryExemption, ChangePowerSave }

abstract class DeviceConditionsHarness {
    abstract val conditions: DeviceConditions

    open val unsupported: Map<ConditionsCapability, String> get() = emptyMap()

    open fun setUnmeteredNetwork(state: ConditionState): Unit = notDeclared()

    open fun setExternalPower(state: ConditionState): Unit = notDeclared()

    open fun setBatteryOptimizationExempt(exempt: Boolean): Unit = notDeclared()

    open fun setPowerSaveOrIdle(active: Boolean): Unit = notDeclared()

    private fun notDeclared(): Nothing = error("Declare the capability in `unsupported` or implement it")
}

/** Conditions are read on every call, never cached. */
abstract class DeviceConditionsContract {
    protected abstract fun newHarness(): DeviceConditionsHarness

    private lateinit var harness: DeviceConditionsHarness

    @Before
    fun createHarness() {
        harness = newHarness()
    }

    private fun need(vararg capability: ConditionsCapability) = requireSimulable(harness.unsupported, *capability)

    @Test
    fun everySkippedCapabilityHasAReason() {
        harness.unsupported.forEach { (capability, reason) ->
            assertTrue("$capability without reason", reason.isNotBlank())
        }
    }

    @Test
    fun unmeteredNetworkFollowsTheDevice() {
        need(ConditionsCapability.ChangeNetwork)
        for (state in listOf(ConditionState.Met, ConditionState.NotMet, ConditionState.Met)) {
            harness.setUnmeteredNetwork(state)
            assertEquals(state, harness.conditions.unmeteredNetwork())
        }
    }

    @Test
    fun externalPowerFollowsTheDevice() {
        need(ConditionsCapability.ChangePower)
        for (state in listOf(ConditionState.Met, ConditionState.NotMet, ConditionState.Met)) {
            harness.setExternalPower(state)
            assertEquals(state, harness.conditions.externalPower())
        }
    }

    @Test
    fun missingDataIsUnknown() {
        need(ConditionsCapability.UnknownState, ConditionsCapability.ChangeNetwork, ConditionsCapability.ChangePower)
        harness.setUnmeteredNetwork(ConditionState.Unknown)
        harness.setExternalPower(ConditionState.Unknown)

        assertEquals(ConditionState.Unknown, harness.conditions.unmeteredNetwork())
        assertEquals(ConditionState.Unknown, harness.conditions.externalPower())
    }

    @Test
    fun batteryExemptionFollowsTheDevice() {
        need(ConditionsCapability.ChangeBatteryExemption)
        for (exempt in listOf(true, false)) {
            harness.setBatteryOptimizationExempt(exempt)
            assertEquals(exempt, harness.conditions.batteryOptimizationExempt())
        }
    }

    @Test
    fun powerSaveFollowsTheDevice() {
        need(ConditionsCapability.ChangePowerSave)
        for (active in listOf(true, false)) {
            harness.setPowerSaveOrIdle(active)
            assertEquals(active, harness.conditions.powerSaveOrIdle())
        }
    }
}
