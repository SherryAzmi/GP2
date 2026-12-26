package com.kneerehab.phone

import org.json.JSONException
import org.json.JSONObject
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL

/** An answer from the website or the knee-rehab server. Status 0 = no answer. */
class Answer(val status: Int, val body: JSONObject = JSONObject()) {
    val ok get() = status in 200..299
}

/** All the app's calls. The website's sign-in cookie is only ever in memory. */
class Web(private val site: String, private val knee: String) {
    @Volatile private var cookie: String? = null
    val hasCookie get() = cookie != null
    val ready get() = site.isNotEmpty() && knee.isNotEmpty()

    fun forgetCookie() { cookie = null }

    /** The website, as the signed-in doctor. */
    fun site(method: String, path: String, body: JSONObject? = null, withCookie: Boolean = true): Answer {
        val headers = mutableMapOf<String, String>()
        if (withCookie) cookie?.let { headers["Cookie"] = it }
        if (method != "GET") headers["X-Requested-With"] = "ngar"
        return call(site + path, method, headers, body) { set ->
            if (withCookie) set.find { it.startsWith("$COOKIE=") }?.let {
                val mine = it.substringBefore(';')
                cookie = mine.takeIf { mine.length > COOKIE.length + 1 }
            }
        }
    }

    /** The knee-rehab server, as this phone. */
    fun knee(method: String, path: String, token: String, device: String, doctor: String, body: JSONObject? = null) =
        call(knee + path, method, mapOf("Authorization" to "Bearer $token", "X-Device-Id" to device, "X-Doctor-Id" to doctor,
            "X-App" to "phone/${BuildConfig.VERSION_NAME}"), body)

    private fun call(address: String, method: String, headers: Map<String, String>, body: JSONObject?, cookies: (List<String>) -> Unit = {}): Answer {
        var connection: HttpURLConnection? = null
        return try {
            connection = URL(address).openConnection() as HttpURLConnection
            connection.requestMethod = method
            connection.connectTimeout = 15_000
            connection.readTimeout = 20_000
            connection.useCaches = false
            connection.instanceFollowRedirects = false // never hand a key to another address
            for ((name, value) in headers) connection.setRequestProperty(name, value)
            if (body != null) {
                connection.doOutput = true
                connection.setRequestProperty("Content-Type", "application/json")
                connection.outputStream.use { it.write(body.toString().toByteArray()) }
            }
            val status = connection.responseCode
            cookies(connection.headerFields.filterKeys { it.equals("Set-Cookie", true) }.values.flatten())
            val text = (if (status >= 400) connection.errorStream else connection.inputStream)?.use { String(it.readBytes()) }.orEmpty()
            try {
                Answer(status, JSONObject(text))
            } catch (_: JSONException) {
                Answer(if (status in 200..299) 502 else status) // some other page, for example a hotel's Wi-Fi sign-in
            }
        } catch (_: IOException) {
            Answer(0)
        } finally {
            connection?.disconnect()
        }
    }

    private companion object {
        const val COOKIE = "__Host-mj_sid"
    }
}

/** Something the doctor must be told; [text] is a string resource. */
class Trouble(val text: Int, vararg val values: Any) : Exception()

fun Answer.orTrouble(): Answer = if (ok) this else throw Trouble(when (status) {
    0 -> R.string.no_internet
    401 -> R.string.sign_in_again
    403 -> R.string.no_access
    429 -> R.string.slow_down
    else -> if (status >= 500) R.string.server_problem else R.string.refused
})

/** JSON null, missing and "" are all null here. */
fun JSONObject.text(name: String): String? = if (isNull(name)) null else optString(name).ifEmpty { null }
fun JSONObject.number(name: String): Double? = if (isNull(name)) null else optDouble(name).takeUnless { it.isNaN() }
fun JSONObject.rows(name: String): List<JSONObject> = optJSONArray(name)?.let { a -> (0 until a.length()).mapNotNull { a.optJSONObject(it) } }.orEmpty()
