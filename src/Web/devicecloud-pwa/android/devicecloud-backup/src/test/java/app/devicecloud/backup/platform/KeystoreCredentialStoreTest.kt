package app.devicecloud.backup.platform

import android.content.Context
import android.security.keystore.KeyPermanentlyInvalidatedException
import android.security.keystore.KeyProperties
import androidx.test.core.app.ApplicationProvider
import app.devicecloud.engine.platform.CredentialKeyUnusable
import app.devicecloud.engine.platform.CredentialUnreadable
import app.devicecloud.engine.platform.StoredCredential
import java.io.File
import java.io.IOException
import java.security.InvalidKeyException
import java.security.ProviderException
import java.security.UnrecoverableKeyException
import java.time.Instant
import javax.crypto.Cipher
import javax.crypto.SecretKey
import javax.crypto.spec.SecretKeySpec
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class KeystoreCredentialStoreTest {
    private val context: Context = ApplicationProvider.getApplicationContext()
    private val directory = KeystoreCredentialStore.directoryOf(context)
    private val file = File(directory, "credential.bin")
    private val temporary = File(directory, "credential.bin.tmp")
    private val keys = JvmCredentialKeys()

    private val first = StoredCredential(
        refreshToken = "rt-first-secret-0123456789",
        deviceId = "8a1f0c1e-1111-4c1a-9a55-000000000001",
        serverUrls = listOf("https://nas.local:8443"),
        issuedAt = Instant.parse("2026-05-01T10:11:12.345Z"),
    )
    private val second = first.copy(refreshToken = "rt-second-secret-9876543210")

    private val synced = mutableListOf<File>()

    private fun store(beforeRename: () -> Unit = {}) =
        KeystoreCredentialStore(directory, keys, { synced += it }, beforeRename)

    private fun load() = runBlocking { store().load() }

    private fun save(credential: StoredCredential) = runBlocking { store().save(credential) }

    private fun assertUnreadable(): Throwable {
        val failure = runCatching { load() }.exceptionOrNull()
        assertTrue("expected CredentialUnreadable but was $failure", failure is CredentialUnreadable)
        return failure!!
    }

    @Test
    fun fileIsInTheNotBackedUpFolderWithoutClearText() {
        save(first)

        assertEquals(File(context.noBackupFilesDir, "credential/credential.bin"), file)
        assertTrue("no file", file.isFile)
        val content = String(file.readBytes(), Charsets.ISO_8859_1)
        listOf(first.refreshToken, first.deviceId, "nas.local", "refreshToken").forEach {
            assertFalse("$it in clear", content.contains(it))
        }
        assertFalse(temporary.exists())
    }

    @Test
    fun fileIsFormatVersionIvLengthIvAndCiphertextWithFixedAssociatedData() {
        save(first)

        assertTrue("no file", file.isFile)
        val bytes = file.readBytes()
        assertEquals(1, bytes[0].toInt())
        assertEquals(12, bytes[1].toInt())
        val json = String(decrypt(bytes, keys.key!!), Charsets.UTF_8)
        assertTrue(json.contains(first.refreshToken))
        assertTrue(json.contains("formatVersion"))
    }

    @Test
    fun foldersAreSyncedOnceTheirEntriesChange() {
        save(first)
        assertEquals(listOf(context.noBackupFilesDir, directory), synced)
        synced.clear()

        runBlocking { store().delete() }

        assertEquals(listOf(directory), synced)
    }

    @Test
    fun everySaveUsesANewIv() {
        save(first)
        val one = file.takeIf { it.isFile }?.readBytes()
        save(first)

        assertNotEquals(one?.toList(), file.takeIf { it.isFile }?.readBytes()?.toList())
    }

    @Test
    fun crashBeforeTheRenameKeepsThePreviousCredentialAndTheTemporaryIsRemoved() {
        save(first)
        // An Error leaves the store as a dead process would: with the temporary written.
        val crash = runCatching { runBlocking { store { throw SimulatedProcessDeath() }.save(second) } }

        assertTrue(crash.exceptionOrNull() is SimulatedProcessDeath)
        assertTrue("the temporary must be written before the rename", temporary.isFile)
        assertEquals(first, load())
        assertFalse("temporary not removed", temporary.exists())
    }

    @Test
    fun temporaryWithoutCredentialIsRemovedAndNothingIsLoaded() {
        directory.mkdirs()
        temporary.writeBytes(byteArrayOf(1, 2, 3))

        assertEquals(null, load())
        assertFalse(temporary.exists())
    }

    @Test
    fun lostKeyIsUnreadableAndTheFileIsKept() {
        save(first)
        val bytes = file.takeIf { it.isFile }?.readBytes()
        keys.key = null

        assertUnreadable()
        assertArrayEquals(bytes, file.readBytes())
        assertEquals(null, keys.key)
    }

    @Test
    fun fileOfAnotherPhoneIsUnreadable() {
        save(first)
        keys.create()

        assertUnreadable()
        assertTrue(file.isFile)
    }

    @Test
    fun damagedFilesAreUnreadableAndKept() {
        save(first)
        assertTrue("no file", file.isFile)
        val good = file.readBytes()
        val damaged = mapOf(
            "empty" to ByteArray(0),
            "header only" to good.copyOf(2),
            "truncated" to good.copyOf(good.size - 1),
            "flipped bit" to good.copyOf().also { it[it.size - 1] = (it[it.size - 1].toInt() xor 1).toByte() },
            "unknown format version" to good.copyOf().also { it[0] = 2 },
            "wrong IV length" to good.copyOf().also { it[1] = 100 },
        )
        for ((name, bytes) in damaged) {
            file.writeBytes(bytes)

            val failure = runCatching { load() }.exceptionOrNull()

            assertTrue("$name: $failure", failure is CredentialUnreadable)
            assertArrayEquals(name, bytes, file.readBytes())
        }
    }

    @Test
    fun contentThatCannotBeParsedIsUnreadableWithoutLeakingIt() {
        keys.create()
        directory.mkdirs()
        file.writeBytes(envelope("""{"refreshToken":"rt-leak-me" broken""", keys.key!!))

        val failure = assertUnreadable()

        assertFalse(failure.stackTraceToString().contains("rt-leak-me"))
    }

    @Test
    fun failureOfTheKeystoreIsNotReportedAsUnreadable() {
        save(first)
        val broken = object : CredentialKeys {
            override fun existing(): SecretKey = throw ProviderException("Keystore daemon not available")
            override fun create(): SecretKey = throw AssertionError("must not create a key on load")
            override fun delete() = throw AssertionError("must not delete the key on load")
        }

        val failure = runCatching { runBlocking { KeystoreCredentialStore(directory, broken, {}).load() } }

        assertTrue("$failure", failure.exceptionOrNull() is ProviderException)
    }

    @Test
    fun keyThatCannotBeRecoveredRightNowIsNotReportedAsUnreadable() {
        save(first)
        val flaky = object : CredentialKeys by keys {
            override fun existing(): SecretKey = throw UnrecoverableKeyException("Keystore busy")
        }

        val failure = runCatching { runBlocking { KeystoreCredentialStore(directory, flaky, {}).load() } }

        assertTrue("$failure", failure.exceptionOrNull() is UnrecoverableKeyException)
        assertEquals(first, load())
    }

    @Test
    fun invalidatedKeyIsReplacedOnSave() {
        save(first)
        var failures = 1
        val store = KeystoreCredentialStore(directory, keys, {}, initEncryption = { cipher, key ->
            if (failures-- > 0) throw KeyPermanentlyInvalidatedException()
            cipher.init(Cipher.ENCRYPT_MODE, key)
        })

        runBlocking { store.save(second) }

        assertEquals(2, keys.created)
        assertEquals(second, load())
    }

    @Test
    fun savingWithAKeyThatCannotBeRecoveredSaysThatTheKeyIsUnusableAndKeepsTheFile() {
        save(first)
        val unrecoverable = object : CredentialKeys by keys {
            override fun existing(): SecretKey = throw UnrecoverableKeyException("Broken key")
        }

        val failure = runCatching { runBlocking { KeystoreCredentialStore(directory, unrecoverable, {}).save(second) } }

        assertTrue("$failure", failure.exceptionOrNull() is CredentialKeyUnusable)
        assertEquals(first, load())
    }

    @Test
    fun anyOtherEncryptionFailureKeepsTheKeyAndThePreviousCredential() {
        save(first)
        val store = KeystoreCredentialStore(directory, keys, {}, initEncryption = { _, _ ->
            throw InvalidKeyException("Keystore operation failed")
        })

        val failure = runCatching { runBlocking { store.save(second) } }

        assertTrue("$failure", failure.exceptionOrNull() is InvalidKeyException)
        assertEquals(1, keys.created)
        assertEquals(first, load())
    }

    @Test
    fun deleteRemovesTheKeySoThatAnUnrecoverableOneDoesNotPreventRelinking() {
        save(first)

        runBlocking { store().delete() }

        assertEquals(null, keys.key)
        assertFalse(file.exists())
        save(second)
        assertEquals(second, load())
    }

    @Test
    fun deleteRemovesTheKeyWithoutAskingForIt() {
        keys.create()
        val unrecoverable = object : CredentialKeys by keys {
            override fun existing(): SecretKey = throw UnrecoverableKeyException("Broken key")
        }

        runBlocking { KeystoreCredentialStore(directory, unrecoverable, {}).delete() }

        assertEquals(null, keys.key)
    }

    @Test
    fun failedFolderSyncAfterTheRenameLeavesOneOfTheTwoCredentialsWhole() {
        save(first)
        val store = KeystoreCredentialStore(directory, keys, { if (it == directory) throw IOException("fsync failed") })

        val failure = runCatching { runBlocking { store.save(second) } }

        assertTrue("$failure", failure.exceptionOrNull() is IOException)
        val kept = load()
        assertTrue("$kept", kept == first || kept == second)
        assertFalse(temporary.exists())
    }

    @Test
    fun retryAfterAFailedParentSyncSyncsTheParentAgain() {
        var failing = true
        val store = KeystoreCredentialStore(directory, keys, {
            if (failing && it == context.noBackupFilesDir) throw IOException("fsync failed")
            synced += it
        })
        runCatching { runBlocking { store.save(first) } }
        failing = false

        runBlocking { store.save(first) }

        assertEquals(listOf(context.noBackupFilesDir, directory), synced)
        assertEquals(first, load())
    }

    @Test
    fun parentIsSyncedBeforeTheFileAndTheFolderAfterTheRename() {
        val events = mutableListOf<String>()
        val store = KeystoreCredentialStore(
            directory,
            keys,
            syncFolder = { events += if (it == directory) "sync folder" else "sync parent" },
            syncFile = { events += "sync file" },
            rename = { from, to ->
                events += "rename"
                assertTrue(from.renameTo(to))
            },
        )

        runBlocking { store.save(first) }

        assertEquals(listOf("sync parent", "sync file", "rename", "sync folder"), events)
    }

    @Test
    fun keyIsAes256GcmWithoutUserAuthenticationNorUnlockedDevice() {
        val spec = credentialKeySpec(strongBox = false)

        assertEquals("devicecloud-credential-v1", spec.keystoreAlias)
        assertEquals(KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT, spec.purposes)
        assertEquals(256, spec.keySize)
        assertArrayEquals(arrayOf(KeyProperties.BLOCK_MODE_GCM), spec.blockModes)
        assertArrayEquals(arrayOf(KeyProperties.ENCRYPTION_PADDING_NONE), spec.encryptionPaddings)
        assertTrue(spec.isRandomizedEncryptionRequired)
        assertFalse(spec.isUserAuthenticationRequired)
        assertFalse(spec.isUnlockedDeviceRequired)
        assertFalse(spec.isStrongBoxBacked)
        assertTrue(credentialKeySpec(strongBox = true).isStrongBoxBacked)
    }

    @Test
    fun strongBoxIsUsedWhenDeclared() {
        val asked = mutableListOf<Boolean>()

        preferringStrongBox(declared = true) { asked += it }

        assertEquals(listOf(true), asked)
    }

    @Test
    fun failingStrongBoxFallsBackToTheTee() {
        val asked = mutableListOf<Boolean>()

        val result = preferringStrongBox(declared = true) { strongBox ->
            asked += strongBox
            if (strongBox) throw ProviderException("StrongBox unavailable")
            "tee"
        }

        assertEquals("tee", result)
        assertEquals(listOf(true, false), asked)
    }

    @Test
    fun phoneWithoutStrongBoxGoesStraightToTheTee() {
        val asked = mutableListOf<Boolean>()

        preferringStrongBox(declared = false) { asked += it }

        assertEquals(listOf(false), asked)
    }

    @Test
    fun strongBoxKeyThatDoesNotEncryptFallsBackToTheTee() {
        val asked = mutableListOf<Boolean>()

        val result = preferringStrongBox(
            declared = true,
            verify = { key: String -> if (key == "strongbox") throw InvalidKeyException("cannot encrypt") },
        ) { strongBox ->
            asked += strongBox
            if (strongBox) "strongbox" else "tee"
        }

        assertEquals("tee", result)
        assertEquals(listOf(true, false), asked)
    }

    @Test
    fun probeAcceptsAKeyThatEncryptsAndRejectsOneThatDoesNot() {
        roundTrip(newAesKey())

        val failure = runCatching { roundTrip(SecretKeySpec(ByteArray(5), "AES")) }

        assertTrue("$failure", failure.exceptionOrNull() is InvalidKeyException)
    }

    @Test
    fun folderCreatedByAnotherInstanceMeanwhileIsUsed() {
        val raced = LosingTheCreation(directory.path)

        runBlocking { KeystoreCredentialStore(raced, keys, {}).save(first) }

        assertEquals(first, load())
    }

    private class SimulatedProcessDeath : Error()

    private fun decrypt(bytes: ByteArray, key: SecretKey): ByteArray {
        val iv = bytes.copyOfRange(2, 2 + bytes[1])
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.DECRYPT_MODE, key, javax.crypto.spec.GCMParameterSpec(128, iv))
        cipher.updateAAD("app.devicecloud.android/credential/v1".toByteArray())
        return cipher.doFinal(bytes, 2 + bytes[1], bytes.size - 2 - bytes[1])
    }

    private fun envelope(plain: String, key: SecretKey): ByteArray {
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, key)
        cipher.updateAAD("app.devicecloud.android/credential/v1".toByteArray())
        val sealed = cipher.doFinal(plain.toByteArray())
        return byteArrayOf(1, cipher.iv.size.toByte()) + cipher.iv + sealed
    }
}
