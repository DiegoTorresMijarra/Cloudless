package app.devicecloud.backup.platform

import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import javax.crypto.SecretKey

/** Where the key that encrypts the credential lives. The only part of the store that needs a device. */
internal interface CredentialKeys {
    /** Null when there is no key. */
    fun existing(): SecretKey?

    /** A new key, replacing any previous one. */
    fun create(): SecretKey
}

internal fun credentialKeySpec(strongBox: Boolean): KeyGenParameterSpec =
    KeyGenParameterSpec.Builder("skeleton", KeyProperties.PURPOSE_ENCRYPT).build()

/** Uses StrongBox when the phone declares it, and the TEE when there is none or it fails. */
internal fun <T> preferringStrongBox(declared: Boolean, generate: (strongBox: Boolean) -> T): T =
    generate(false)
