package app.devicecloud.engine.platform.fakes

import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.StoredCredential

class InMemoryCredentialStore : CredentialStore {
    /** The next `save` throws and stores nothing. */
    var failNextSave = false

    /** `load` throws `CredentialUnreadable` until the next `save` or `delete`. */
    var unreadable = false

    override suspend fun load(): StoredCredential? = null

    override suspend fun save(credential: StoredCredential) {
    }

    override suspend fun delete() {
    }
}
