package app.devicecloud.engine.platform.fakes

import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.CredentialUnreadable
import app.devicecloud.engine.platform.StoredCredential
import java.io.IOException

class InMemoryCredentialStore : CredentialStore {
    /** The next `save` throws and stores nothing. */
    var failNextSave = false

    /** `load` throws `CredentialUnreadable` until the next `save` or `delete`. */
    var unreadable = false

    private var stored: StoredCredential? = null

    override suspend fun load(): StoredCredential? {
        if (unreadable) throw CredentialUnreadable("The stored credential cannot be decrypted")
        return stored
    }

    override suspend fun save(credential: StoredCredential) {
        if (failNextSave) {
            failNextSave = false
            throw IOException("The credential could not be written")
        }
        stored = credential
        unreadable = false
    }

    override suspend fun delete() {
        stored = null
        unreadable = false
    }
}
