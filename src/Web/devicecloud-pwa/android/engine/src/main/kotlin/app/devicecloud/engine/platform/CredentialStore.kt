package app.devicecloud.engine.platform

import java.time.Instant

/** The Device credential (app-android.md §8.2). Its text form never carries the refresh token. */
data class StoredCredential(
    val refreshToken: String,
    val deviceId: String,
    val serverUrls: List<String>,
    val issuedAt: Instant,
    val formatVersion: Int = 1,
    /** The user confirmed the owner account: false from the exchange until then (app-android.md §8.1). */
    val confirmed: Boolean = false,
) {
    override fun toString(): String = "StoredCredential(deviceId=$deviceId, refreshToken=<redacted>)"
}

/**
 * The stored credential cannot be decrypted or parsed. Its message and cause never carry the content.
 */
/** The key that protects the credential can no longer be used to save: the stored one has to go first. */
class CredentialKeyUnusable(cause: Throwable? = null) : Exception("The key of the credential cannot be used", cause)

class CredentialUnreadable(message: String, cause: Throwable? = null) : Exception(message, cause)

interface CredentialStore {
    /** Null when there is no credential. Throws [CredentialUnreadable] and leaves the stored data as is. */
    suspend fun load(): StoredCredential?

    /** Atomic and durable: when it throws, the previous credential is intact. */
    suspend fun save(credential: StoredCredential)

    suspend fun delete()
}
