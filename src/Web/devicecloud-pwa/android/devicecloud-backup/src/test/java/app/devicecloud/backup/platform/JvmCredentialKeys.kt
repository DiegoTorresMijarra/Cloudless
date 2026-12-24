package app.devicecloud.backup.platform

import javax.crypto.KeyGenerator
import javax.crypto.SecretKey

/** Stands in for the Android Keystore, which Robolectric lacks: a plain AES key of the JVM. */
internal class JvmCredentialKeys : CredentialKeys {
    var key: SecretKey? = null
    var created = 0

    override fun existing(): SecretKey? = key

    override fun create(): SecretKey = newAesKey().also {
        created++
        key = it
    }

    override fun delete() {
        key = null
    }
}

internal fun newAesKey(): SecretKey = KeyGenerator.getInstance("AES").apply { init(256) }.generateKey()
