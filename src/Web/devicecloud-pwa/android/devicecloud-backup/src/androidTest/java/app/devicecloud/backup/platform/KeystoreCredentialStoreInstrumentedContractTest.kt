package app.devicecloud.backup.platform

import android.content.Context
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.contract.CredentialStoreContract
import app.devicecloud.engine.platform.contract.CredentialStoreHarness
import java.io.IOException
import org.junit.runner.RunWith

/** The contract of `CredentialStore` with the real Android Keystore. */
@RunWith(AndroidJUnit4::class)
class KeystoreCredentialStoreInstrumentedContractTest : CredentialStoreContract() {
    override fun newHarness(): CredentialStoreHarness = object : CredentialStoreHarness() {
        private val context: Context = ApplicationProvider.getApplicationContext()
        private val directory = KeystoreCredentialStore.directoryOf(context)
        private var failing = false

        init {
            forgetCredential(context)
        }

        override fun newStore(): CredentialStore =
            KeystoreCredentialStore(directory, AndroidKeystoreKeys(context), beforeRename = {
                if (failing) {
                    failing = false
                    throw IOException("Injected failure before the rename")
                }
            })

        override fun failNextSave() {
            failing = true
        }

        override fun makeUnreadable() = deleteKey()
    }
}
