package app.devicecloud.backup.platform

import androidx.test.core.app.ApplicationProvider
import app.devicecloud.engine.platform.contract.EngineStateStoreContract
import app.devicecloud.engine.platform.contract.EngineStateStoreHarness
import app.devicecloud.engine.platform.fakes.InMemoryCredentialStore
import org.junit.After
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class SqliteEngineStateStoreContractTest : EngineStateStoreContract() {
    private val stores = mutableListOf<SqliteEngineStateStore>()

    override fun newHarness(): EngineStateStoreHarness = object : EngineStateStoreHarness() {
        override fun newStore(): SqliteEngineStateStore {
            stores.forEach { it.close() }
            return SqliteEngineStateStore(ApplicationProvider.getApplicationContext(), InMemoryCredentialStore())
                .also { stores += it }
        }
    }

    @After
    fun closeStores() = stores.forEach { it.close() }
}
