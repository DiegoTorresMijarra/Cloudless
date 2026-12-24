package app.devicecloud.engine.platform

/** `Unknown` = the system does not give the datum (§7.2). */
enum class ConditionState { Met, NotMet, Unknown }

interface DeviceConditions {
    fun unmeteredNetwork(): ConditionState
    fun externalPower(): ConditionState
    fun batteryOptimizationExempt(): Boolean
    /** Doze or battery saver, for the status screen. */
    fun powerSaveOrIdle(): Boolean
}
