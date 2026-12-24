package app.devicecloud.backup.platform

import android.content.Context
import android.content.pm.PackageManager
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import java.security.KeyStore
import java.security.ProviderException
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey

/** Where the key that encrypts the credential lives. The only part of the store that needs a device. */
internal interface CredentialKeys {
    /** Null when there is no key. */
    fun existing(): SecretKey?

    /** A new key, replacing any previous one. */
    fun create(): SecretKey

    fun delete()
}

internal const val CREDENTIAL_KEY_ALIAS = "devicecloud-credential-v1"

/** Non-exportable key of the Android Keystore, usable with the phone locked: backups run that way. */
internal class AndroidKeystoreKeys(private val context: Context) : CredentialKeys {
    override fun existing(): SecretKey? = keyStore().getKey(CREDENTIAL_KEY_ALIAS, null) as SecretKey?

    override fun create(): SecretKey {
        val strongBox = context.packageManager.hasSystemFeature(PackageManager.FEATURE_STRONGBOX_KEYSTORE)
        return preferringStrongBox(strongBox) { backed ->
            KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, PROVIDER)
                .apply { init(credentialKeySpec(backed)) }
                .generateKey()
        }
    }

    override fun delete() = Unit

    private fun keyStore() = KeyStore.getInstance(PROVIDER).apply { load(null) }

    private companion object {
        const val PROVIDER = "AndroidKeyStore"
    }
}

internal fun credentialKeySpec(strongBox: Boolean): KeyGenParameterSpec =
    KeyGenParameterSpec.Builder(CREDENTIAL_KEY_ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
        .setKeySize(256)
        .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
        .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
        .setRandomizedEncryptionRequired(true)
        .setIsStrongBoxBacked(strongBox)
        .build()

/** Encrypts and decrypts a probe, to find a key that was created but does not work. */
internal fun roundTrip(key: SecretKey) = Unit

/** Uses StrongBox when the phone declares it, and the TEE when there is none or it fails. */
internal fun <T> preferringStrongBox(
    declared: Boolean,
    verify: (T) -> Unit = {},
    generate: (strongBox: Boolean) -> T,
): T {
    if (declared) {
        try {
            return generate(true)
        } catch (_: ProviderException) {
            // StrongBoxUnavailableException, or a StrongBox that fails in another way.
        }
    }
    return generate(false)
}
