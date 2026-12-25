package app.devicecloud.backup.platform

import android.content.Context
import app.devicecloud.engine.platform.CredentialStore

/** The release build: nothing between the engine and the stored credential (see the debug variant). */
internal fun credentialStore(context: Context): CredentialStore = KeystoreCredentialStore(context)
