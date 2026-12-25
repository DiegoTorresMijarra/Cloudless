package app.devicecloud.backup.platform

import android.content.Context
import android.os.Process
import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.StoredCredential
import java.io.File
import kotlin.system.exitProcess

/**
 * Debug builds only (issue 0255): the end-to-end test makes the process die with a rotated refresh token received and
 * not yet saved. The release build has its own [credentialStore], without any of this (`verify-apk.sh --release`).
 */
internal fun credentialStore(context: Context): CredentialStore =
    DieBeforeSavingRefresh(KeystoreCredentialStore(context), File(context.noBackupFilesDir, DieBeforeSavingRefresh.MARKER))

internal class DieBeforeSavingRefresh(
    private val delegate: CredentialStore,
    private val marker: File,
    private val die: () -> Nothing = {
        Process.killProcess(Process.myPid())
        exitProcess(0)
    },
) : CredentialStore by delegate {
    override suspend fun save(credential: StoredCredential) {
        delegate.save(credential)
    }

    companion object {
        /** The test creates it with `run-as`; it is used once. */
        const val MARKER = "die-before-saving-refresh"
    }
}
