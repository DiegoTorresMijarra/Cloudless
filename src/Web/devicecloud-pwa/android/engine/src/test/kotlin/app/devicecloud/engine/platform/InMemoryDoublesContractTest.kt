package app.devicecloud.engine.platform

import app.devicecloud.engine.platform.contract.ApkSample
import app.devicecloud.engine.platform.contract.CredentialStoreContract
import app.devicecloud.engine.platform.contract.CredentialStoreHarness
import app.devicecloud.engine.platform.contract.DeviceConditionsContract
import app.devicecloud.engine.platform.contract.DeviceConditionsHarness
import app.devicecloud.engine.platform.contract.EngineStateStoreContract
import app.devicecloud.engine.platform.contract.EngineStateStoreHarness
import app.devicecloud.engine.platform.contract.UpdateInstallerContract
import app.devicecloud.engine.platform.contract.UpdateInstallerHarness
import app.devicecloud.engine.platform.fakes.FakeDeviceConditions
import app.devicecloud.engine.platform.fakes.FakeUpdateInstaller
import app.devicecloud.engine.platform.fakes.InMemoryCredentialStore
import app.devicecloud.engine.platform.fakes.InMemoryEngineStateStore
import app.devicecloud.engine.protocol.v1.ContentHash

class InMemoryCredentialStoreContractTest : CredentialStoreContract() {
    override fun newHarness() = object : CredentialStoreHarness() {
        val store = InMemoryCredentialStore()

        override fun newStore() = store

        override fun failNextSave() {
            store.failNextSave = true
        }

        override fun makeUnreadable() {
            store.unreadable = true
        }
    }
}

class InMemoryEngineStateStoreContractTest : EngineStateStoreContract() {
    override fun newHarness() = object : EngineStateStoreHarness() {
        val store = InMemoryEngineStateStore()

        override fun newStore() = store
    }
}

class FakeDeviceConditionsContractTest : DeviceConditionsContract() {
    override fun newHarness() = object : DeviceConditionsHarness() {
        override val conditions = FakeDeviceConditions()

        override fun setUnmeteredNetwork(state: ConditionState) {
            conditions.network = state
        }

        override fun setExternalPower(state: ConditionState) {
            conditions.power = state
        }

        override fun setBatteryOptimizationExempt(exempt: Boolean) {
            conditions.batteryExempt = exempt
        }

        override fun setPowerSaveOrIdle(active: Boolean) {
            conditions.saveOrIdle = active
        }
    }
}

class FakeUpdateInstallerContractTest : UpdateInstallerContract() {
    override fun newHarness() = object : UpdateInstallerHarness() {
        private val own = setOf("a1".repeat(32))
        override val installer = FakeUpdateInstaller(own).also { it.contentOf = ::hashOf }

        override fun hashOf(file: LocalFile) = ContentHash.parse("sha256:" + "c3".repeat(32))

        private fun sample(name: String, certificates: Set<String>): ApkSample {
            val file = LocalFile("/updates/$name")
            val inspection = ApkInspection("app.devicecloud.android", 2, 29, certificates)
            installer.register(file, inspection)
            return ApkSample(file, inspection)
        }

        override fun ownSignedApk() = sample("own.apk", own)

        override fun otherSignerApk() = sample("other.apk", setOf("b2".repeat(32)))

        override fun notAnApk() = LocalFile("/updates/notes.txt")

        override fun allowUnknownSources(allowed: Boolean) {
            installer.unknownSourcesAllowed = allowed
        }
    }
}
