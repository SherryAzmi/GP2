package com.kneerehab.phone

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import okhttp3.mockwebserver.Dispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.RecordedRequest
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CopyOnWriteArrayList
import javax.crypto.SecretKey
import javax.crypto.spec.SecretKeySpec
import kotlin.math.cos
import kotlin.math.sin

fun model(name: String) = File("src/main/assets/$name").readBytes()

fun resource(name: String) = object {}.javaClass.getResourceAsStream("/$name")!!.readBytes()

fun person(): Frame {
    val bytes = resource("person.png")
    val bitmap = BitmapFactory.decodeByteArray(bytes, 0, bytes.size)
    val pixels = IntArray(bitmap.width * bitmap.height)
    bitmap.getPixels(pixels, 0, bitmap.width, 0, 0, bitmap.width, bitmap.height)
    return Frame(bitmap.width, bitmap.height, pixels)
}

/** Saves a picture to look at, in app/build/test-pictures. */
fun keep(bitmap: Bitmap, name: String) {
    val file = File("build/test-pictures/$name.png")
    file.parentFile!!.mkdirs()
    file.outputStream().use { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }
}

fun Frame.toBitmap(): Bitmap = Bitmap.createBitmap(pixels, width, height, Bitmap.Config.ARGB_8888)

/** KneeTracker's self-test figure: 1280 x 720, side on, knee angles in degrees. */
fun body(left: Double, right: Double, hideLeft: Boolean = false, squeeze: Double = 1.0): Pose {
    val points = FloatArray(52)
    val scores = FloatArray(26) { 0.9f }
    fun put(i: Int, x: Double, y: Double) {
        points[2 * i] = (640 + (x - 640) * squeeze).toFloat()
        points[2 * i + 1] = y.toFloat()
    }
    for (i in 0 until 26) put(i, 640.0, 90.0)
    listOf(left to 605.0, right to 675.0).forEachIndexed { side, (angle, x) ->
        val r = Math.toRadians(angle)
        val sx = 180 * sin(r)
        val sy = 180 * cos(r)
        put(5 + side, x, 160.0)
        put(7 + side, x + 45, 240.0)
        put(9 + side, x + 90, 300.0)
        put(11 + side, x, 345.0)
        put(13 + side, x, 490.0)
        put(15 + side, x + sx, 490 + sy)
        put(20 + side, x + sx + 35, 505 + sy)
        put(22 + side, x + sx + 30, 505 + sy)
        put(24 + side, x + sx - 10, 498 + sy)
    }
    if (hideLeft) for (i in intArrayOf(13, 15, 20, 22, 24)) scores[i] = 0.1f
    return Pose(points, scores)
}

const val AHMAD = "11111111-1111-4111-8111-111111111111"
const val MONA = "22222222-2222-4222-8222-222222222222"
const val LONG = "33333333-3333-4333-8333-333333333333"

/** The website and the knee-rehab server in one, with made-up people. [status] answers a path with an error. */
class FakeServer : Dispatcher() {
    val server = MockWebServer().also { it.dispatcher = this; it.start() }
    val address get() = server.url("").toString().trimEnd('/')
    val status = mutableMapOf<String, Int>()
    val saved = ConcurrentHashMap<String, JSONObject>()
    val asked = CopyOnWriteArrayList<String>()
    var role = "physio"
    var mfa = false
    var token = "mjar_one"
    var linked: String? = AHMAD
    var sessions = "[]"
    var settings = """{"version":4,"main_leg":"Right","safety_limit":100,"comfortable_max":80,"extension_goal":10}"""

    fun web() = Web(address, address)

    private fun answer(status: Int, body: String = "{}") = MockResponse().setResponseCode(status).setHeader("Content-Type", "application/json").setBody(body)

    override fun dispatch(request: RecordedRequest): MockResponse {
        val path = request.path!!
        val body = request.body.readUtf8().let { if (it.isEmpty()) JSONObject() else JSONObject(it) }
        asked += "${request.method} $path"
        if (request.method != "GET" && !path.startsWith("/v1/") && request.getHeader("X-Requested-With") != "ngar") return answer(403)
        if (path.startsWith("/v1/")) {
            if (request.getHeader("Cookie") != null) return answer(500) // the website's cookie must never come here
            if (request.getHeader("Authorization") != "Bearer $token") return answer(401)
        } else if (path != "/api/auth/login" && path != "/api/ar/pair" && request.getHeader("Cookie") != "__Host-mj_sid=secret") return answer(401)
        status.entries.find { it.key in path }?.let { return answer(it.value) }
        return when {
            path == "/api/auth/login" -> if (body.getString("password") != "right") answer(401)
                else answer(200, """{"mfa_required":$mfa}""").addHeader("Set-Cookie", "__Host-mj_sid=secret; Path=/; Secure; HttpOnly")
            path == "/api/auth/mfa" -> answer(if (body.getString("code") == "123456") 200 else 401)
            path == "/api/me" -> answer(200, """{"user":{"id":"doctor-1","role":"$role","first_name":"Sara","last_name":"Khalil"}}""")
            path == "/api/physio/ar/pair" -> answer(200, """{"code":"AB12"}""")
            path == "/api/ar/pair" -> answer(200, """{"token":"$token"}""")
            path == "/api/physio/patients" -> answer(200, """{"patients":[
                {"id":"$AHMAD","first_name":"Ahmad","last_name":"Zoubi","dob":"1990-02-01","procedure_type":"ACL reconstruction","side":"right","surgery_date":"2026-11-02"},
                {"id":"$MONA","first_name":"منى","last_name":"عودة","dob":"1975-07-20","procedure_type":"Total knee replacement","side":"left"},
                {"id":"$LONG","first_name":"Abdulrahman Mohammed","last_name":"Al-Abdulrazzaq Al-Husseini","dob":null,"side":null}]}""")
            path == "/api/physio/vr" -> answer(200, """{"items":[{"id":"m1","patient_id":"$AHMAD","type":"rom_flexion","value":71.2,"side":"right","source":"vr","recorded_at":"2026-12-20T10:00:00.000Z"},
                {"id":"m2","patient_id":"$MONA","type":"rom_flexion","value":33,"side":"left","source":"vr","recorded_at":"2026-12-20T10:00:00.000Z"}]}""")
            path.endsWith("/rehab") -> answer(200)
            path.startsWith("/api/physio/patients/") -> answer(200, """{"user":{"phone":"+970 599 000 000"},"patient":{"height_cm":178,"weight_kg":81,"medical":{"allergies":["Penicillin"],"smoker":false}},
                "summary":{"plan":{"notes":"Twice a week.","rom_goal":120}},"metrics":[{"type":"vas","value":3,"source":"manual","recorded_at":"2026-12-18T10:00:00.000Z"}],
                "rehab":${linked?.let { """{"rehab_id":"$it"}""" }}}""")
            path == "/v1/me" -> answer(200, """{"ok":true}""")
            path == "/v1/readings" -> { val id = body.getString("id"); answer(if (saved.put(id, body) == null) 201 else 200) }
            path.endsWith("/void") || path.endsWith("/move") -> { saved[path] = body; answer(200) }
            path.startsWith("/v1/patients/") -> answer(200, JSONObject().put("settings", JSONObject(settings)).put("sessions", if (AHMAD in path) JSONArray(sessions) else JSONArray())
                .put("readings", JSONArray(saved.values.filter { it.optString("patient_id") in path && it.has("samples") }.map { r ->
                    JSONObject(r.toString()).apply { remove("samples"); saved["/v1/readings/${r.getString("id")}/void"]?.let { put("void_reason", it.getString("reason")) } }
                })).toString())
            path.startsWith("/v1/sessions/") -> answer(200, JSONObject(JSONArray(sessions).getJSONObject(0).toString()).put("reps", JSONArray("""[{"n":1,"movement":"Bend","target":48,"best":71.2,"result":"cleared"},{"n":2,"movement":"Bend","target":48,"best":null,"result":"not_measured"}]"""))
                .put("curve", JSONArray((0..200).map { JSONArray(listOf(it * 50, if (it in 90..100) JSONObject.NULL else 40 + 30 * sin(it / 12.0), 48, "Right")) })).toString())
            path.startsWith("/v1/readings/") -> answer(200, saved[path.substringAfterLast('/')].toString())
            else -> answer(404)
        }
    }
}

val testKey: SecretKey = SecretKeySpec(ByteArray(32) { it.toByte() }, "AES") // the PC has no Android key store

const val SESSIONS = """[{"id":"s1","started_at":"2026-12-20T10:00:00.000Z","game":"Beach","origin":"Camera","treated_leg":"Right","movement":"Bend","duration_s":312.5,"success_percent":78,"pain":3,"sent_to_website":true,"not_sent_why":null,"void_reason":null,"device_name":"Unity PC","doctor_name":"Dr Sara Khalil","legs":[{"leg":"Right","best_bend":71.2,"straightest":null}]},
 {"id":"s2","started_at":"2026-12-13T10:00:00.000Z","game":"Football","origin":"Camera","treated_leg":"Right","movement":"Both","duration_s":200,"pain":null,"void_reason":null,"legs":[{"leg":"Right","best_bend":63,"straightest":9}]},
 {"id":"s3","started_at":"2026-12-10T10:00:00.000Z","game":"Beach","origin":"Simulator","treated_leg":"Right","movement":"Bend","duration_s":60,"pain":null,"void_reason":null,"not_sent_why":"simulator","legs":[{"leg":"Right","best_bend":99,"straightest":null}]},
 {"id":"s4","started_at":"2026-12-06T10:00:00.000Z","game":"CheckUp","origin":"Camera","treated_leg":"Right","movement":"Both","duration_s":45,"pain":4,"void_reason":"Wrong patient","legs":[{"leg":"Right","best_bend":120,"straightest":1}]}]"""

fun reading(leg: Leg = Leg.Right, movement: Movement = Movement.Both): Reading {
    val recording = Recording(leg, movement, 90, 100.0, "test", 100.0)
    for (i in 0 until 300) recording.add(100 + i / 30.0, if (i % 50 == 49) null else 10 + i * 0.2)
    return recording.finish()!!
}
