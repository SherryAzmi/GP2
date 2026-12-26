package com.kneerehab.phone

import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.AtomicFile
import android.util.Log
import org.json.JSONObject
import java.io.File
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/**
 * Encrypted files. The key never leaves the phone's own key store. The owner (a doctor's id) is sealed in, so a file
 * put into another doctor's folder does not open.
 */
class Vault(private val key: SecretKey) {
    fun write(file: File, data: JSONObject, owner: String) {
        file.parentFile!!.mkdirs()
        val cipher = Cipher.getInstance(KIND).apply { init(Cipher.ENCRYPT_MODE, key); updateAAD(owner.toByteArray()) }
        val sealed = cipher.iv + cipher.doFinal(data.toString().toByteArray())
        val safe = AtomicFile(file) // a crash half-way leaves the old file
        val out = safe.startWrite()
        try {
            out.write(sealed)
            safe.finishWrite(out)
        } catch (e: Exception) {
            safe.failWrite(out)
            throw e
        }
    }

    /** Null when there is no file or it does not open. */
    fun read(file: File, owner: String): JSONObject? {
        if (!file.exists() && !File(file.path + ".bak").exists()) return null
        return try {
            val all = AtomicFile(file).readFully()
            val cipher = Cipher.getInstance(KIND).apply {
                init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(128, all, 0, IV)); updateAAD(owner.toByteArray())
            }
            JSONObject(String(cipher.doFinal(all, IV, all.size - IV)))
        } catch (e: Exception) {
            Log.w("Vault", "${file.name}: ${e.javaClass.simpleName}")
            null
        }
    }

    companion object {
        private const val KIND = "AES/GCM/NoPadding"
        private const val IV = 12

        fun phoneKey(): SecretKey {
            val store = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
            (store.getKey("moalejii", null) as SecretKey?)?.let { return it }
            return KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore").apply {
                init(KeyGenParameterSpec.Builder("moalejii", KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                    .setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                    .setKeySize(256).build())
            }.generateKey()
        }
    }
}
