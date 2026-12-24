package app.devicecloud.backup.platform

import androidx.test.core.app.ApplicationProvider
import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.contract.CredentialStoreContract
import app.devicecloud.engine.platform.contract.CredentialStoreHarness
import java.io.IOException
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class KeystoreCredentialStoreContractTest : CredentialStoreContract() {
    override fun newHarness(): CredentialStoreHarness = object : CredentialStoreHarness() {
        private val directory = KeystoreCredentialStore.directoryOf(ApplicationProvider.getApplicationContext())
        private val keys = JvmCredentialKeys()
        private var failing = false

        override fun newStore(): CredentialStore = KeystoreCredentialStore(directory, keys, syncFolder = {}, beforeRename = {
            if (failing) {
                failing = false
                throw IOException("Injected failure before the rename")
            }
        })

        override fun failNextSave() {
            failing = true
        }

        override fun makeUnreadable() {
            keys.key = null
        }
    }
}
