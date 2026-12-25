package app.devicecloud.backup.platform

import android.content.Context
import java.security.KeyStore

internal fun deleteKey() {
    KeyStore.getInstance("AndroidKeyStore").apply { load(null) }.deleteEntry(CREDENTIAL_KEY_ALIAS)
}

/** Leaves the phone without credential nor key. */
internal fun forgetCredential(context: Context) {
    KeystoreCredentialStore.directoryOf(context).deleteRecursively()
    deleteKey()
}
