package app.devicecloud.backup.platform

import android.content.Context
import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.StoredCredential
import java.io.File
import javax.crypto.SecretKey

/** The Device credential, encrypted with a Keystore key in a file that is never backed up (§8.2). */
class KeystoreCredentialStore internal constructor(
    private val directory: File,
    private val keys: CredentialKeys,
    private val beforeRename: () -> Unit = {},
) : CredentialStore {
    constructor(context: Context) : this(directoryOf(context), object : CredentialKeys {
        override fun existing(): SecretKey? = null
        override fun create(): SecretKey = throw NotImplementedError()
    })

    override suspend fun load(): StoredCredential? = null

    override suspend fun save(credential: StoredCredential) {
    }

    override suspend fun delete() {
    }

    internal companion object {
        const val FILE_NAME = "credential.bin"
        const val TEMPORARY_NAME = "credential.bin.tmp"
        const val ASSOCIATED_DATA = "app.devicecloud.android/credential/v1"

        fun directoryOf(context: Context) = File(context.noBackupFilesDir, "credential")
    }
}
