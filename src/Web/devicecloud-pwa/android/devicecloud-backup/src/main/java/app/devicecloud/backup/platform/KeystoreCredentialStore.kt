package app.devicecloud.backup.platform

import android.content.Context
import android.security.keystore.KeyPermanentlyInvalidatedException
import android.system.Os
import android.system.OsConstants
import app.devicecloud.engine.platform.CredentialKeyUnusable
import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.CredentialUnreadable
import app.devicecloud.engine.platform.EnginePaths
import app.devicecloud.engine.platform.StoredCredential
import java.io.File
import java.io.FileNotFoundException
import java.io.FileOutputStream
import java.io.IOException
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.security.UnrecoverableKeyException
import java.time.Instant
import java.time.format.DateTimeParseException
import javax.crypto.AEADBadTagException
import javax.crypto.Cipher
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONException
import org.json.JSONObject

/**
 * The Device credential, encrypted with a Keystore key in a file that is never backed up (§8.2).
 *
 * The file is `format version (1 byte) | IV length (1 byte) | IV | AES-GCM ciphertext of the JSON`.
 * Loading never deletes it: what to do with an unreadable credential is decided by the engine.
 * A save that throws leaves the previous credential or the new one, whole.
 */
class KeystoreCredentialStore internal constructor(
    private val directory: File,
    private val keys: CredentialKeys,
    /** Makes the entries of a folder durable; Robolectric cannot open a folder, so tests replace it. */
    private val syncFolder: (File) -> Unit = ::fsyncFolder,
    private val beforeRename: () -> Unit = {},
    private val syncFile: (FileOutputStream) -> Unit = { it.fd.sync() },
    private val rename: (from: File, to: File) -> Unit = ::atomicRename,
    private val initEncryption: (Cipher, SecretKey) -> Unit = { cipher, key -> cipher.init(Cipher.ENCRYPT_MODE, key) },
) : CredentialStore {
    constructor(context: Context) : this(directoryOf(context), AndroidKeystoreKeys(context.applicationContext))

    private val file = File(directory, FILE_NAME)
    private val temporary = File(directory, TEMPORARY_NAME)

    override suspend fun load(): StoredCredential? = locked {
        // Left by a process that died while saving: the credential file is still the previous one.
        temporary.delete()
        val sealed = try {
            file.readBytes()
        } catch (failure: FileNotFoundException) {
            // The same exception also means that the file is there and cannot be opened.
            if (file.exists()) throw failure
            null
        }
        sealed?.let { parse(open(it)) }
    }

    override suspend fun save(credential: StoredCredential) = locked {
        val sealed = seal(serialize(credential))
        // Another thread may create it meanwhile, which is not a failure.
        Files.createDirectories(directory.toPath())
        // Every time: an earlier save may have created the folder and failed to sync its entry.
        syncFolder(directory.parentFile!!)
        FileOutputStream(temporary).use {
            it.write(sealed)
            syncFile(it)
        }
        beforeRename()
        rename(temporary, file)
        syncFolder(directory)
    }

    /** Takes the key too: one that cannot be recovered would otherwise fail every later save. */
    override suspend fun delete() = locked {
        temporary.delete()
        if (file.exists()) {
            if (!file.delete()) throw IOException("Cannot delete the credential")
            syncFolder(directory)
        }
        keys.delete()
    }

    private suspend fun <T> locked(block: () -> T): T = withContext(threads) {
        synchronized(lock) { block() }
    }

    private fun seal(plain: ByteArray): ByteArray {
        val existing = try {
            keys.existing()
        } catch (failure: UnrecoverableKeyException) {
            // Only deleting it helps, and that takes the stored credential: the caller decides.
            throw CredentialKeyUnusable(failure)
        }
        val key = existing ?: keys.create()
        val cipher = try {
            encryptingWith(key)
        } catch (_: KeyPermanentlyInvalidatedException) {
            // It cannot encrypt again. Any other failure may pass, and the key still opens the file.
            encryptingWith(keys.create())
        }
        cipher.updateAAD(ASSOCIATED_DATA.toByteArray())
        val encrypted = cipher.doFinal(plain)
        val iv = cipher.iv
        return byteArrayOf(FORMAT_VERSION, iv.size.toByte()) + iv + encrypted
    }

    private fun encryptingWith(key: SecretKey): Cipher =
        Cipher.getInstance(TRANSFORMATION).also { initEncryption(it, key) }

    /** Only what proves that the content is lost is unreadable; other Keystore failures propagate. */
    private fun open(sealed: ByteArray): ByteArray {
        if (sealed.size < HEADER_BYTES) throw CredentialUnreadable("The credential file is truncated")
        if (sealed[0] != FORMAT_VERSION) throw CredentialUnreadable("Unknown credential format version")
        val ivLength = sealed[1].toInt()
        val start = HEADER_BYTES + ivLength
        if (ivLength != IV_BYTES || sealed.size < start + TAG_BITS / 8) {
            throw CredentialUnreadable("The credential file is corrupt")
        }
        val key: SecretKey
        val cipher = Cipher.getInstance(TRANSFORMATION)
        try {
            key = keys.existing() ?: throw CredentialUnreadable("The credential key is gone")
            val iv = sealed.copyOfRange(HEADER_BYTES, start)
            cipher.init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(TAG_BITS, iv))
            cipher.updateAAD(ASSOCIATED_DATA.toByteArray())
            return cipher.doFinal(sealed, start, sealed.size - start)
        } catch (failure: KeyPermanentlyInvalidatedException) {
            throw CredentialUnreadable("The credential key was invalidated", failure)
        } catch (failure: AEADBadTagException) {
            throw CredentialUnreadable("The credential cannot be decrypted", failure)
        }
    }

    private fun serialize(credential: StoredCredential): ByteArray = JSONObject()
        .put("refreshToken", credential.refreshToken)
        .put("deviceId", credential.deviceId)
        .put("serverUrls", JSONArray(credential.serverUrls))
        .put("issuedAt", credential.issuedAt.toString())
        .put("formatVersion", credential.formatVersion)
        .put("confirmed", credential.confirmed)
        .toString()
        .toByteArray()

    // The causes are dropped: the messages of JSONException quote the text being parsed.
    private fun parse(plain: ByteArray): StoredCredential = try {
        val json = JSONObject(String(plain, Charsets.UTF_8))
        val urls = json.getJSONArray("serverUrls")
        StoredCredential(
            refreshToken = json.getString("refreshToken"),
            deviceId = json.getString("deviceId"),
            serverUrls = List(urls.length()) { urls.getString(it) },
            issuedAt = Instant.parse(json.getString("issuedAt")),
            formatVersion = json.getInt("formatVersion"),
            confirmed = json.getBoolean("confirmed"),
        )
    } catch (_: JSONException) {
        throw CredentialUnreadable("The credential content is not valid")
    } catch (_: DateTimeParseException) {
        throw CredentialUnreadable("The credential content is not valid")
    }

    internal companion object {
        const val FILE_NAME = "credential.bin"
        const val TEMPORARY_NAME = "credential.bin.tmp"
        const val ASSOCIATED_DATA = "app.devicecloud.android/credential/v1"
        private const val TRANSFORMATION = "AES/GCM/NoPadding"
        private const val FORMAT_VERSION: Byte = 1
        private const val HEADER_BYTES = 2
        private const val IV_BYTES = 12
        private const val TAG_BITS = 128

        /** Its own threads: calls that wait for a server must not keep the credential from being saved. */
        @OptIn(ExperimentalCoroutinesApi::class)
        private val threads = Dispatchers.IO.limitedParallelism(1)

        /** One per process, which is the only one that touches the file. */
        private val lock = Any()

        fun directoryOf(context: Context) =
            File(EnginePaths(context.noBackupFilesDir.path).credentialDirectory)
    }
}

private fun atomicRename(from: File, to: File) {
    Files.move(from.toPath(), to.toPath(), StandardCopyOption.ATOMIC_MOVE)
}

private fun fsyncFolder(folder: File) {
    val descriptor = Os.open(folder.path, OsConstants.O_RDONLY, 0)
    try {
        Os.fsync(descriptor)
    } finally {
        Os.close(descriptor)
    }
}
