package com.kneerehab.phone

import android.content.Context
import android.os.Build
import android.util.Base64
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.security.MessageDigest
import java.security.SecureRandom
import java.time.Instant
import java.time.LocalDate
import java.time.Period
import java.time.temporal.ChronoUnit
import java.util.UUID
import javax.crypto.SecretKeyFactory
import javax.crypto.spec.PBEKeySpec

/** A date the way the server wants it: UTC with milliseconds. */
fun stamp(time: Instant): String = time.truncatedTo(ChronoUnit.MILLIS).toString().let { if ('.' in it) it else it.dropLast(1) + ".000Z" }

/** A patient in the doctor's list, as the website gives it. */
class Patient(val json: JSONObject) {
    val id: String get() = json.getString("id")
    val name get() = "${json.text("first_name").orEmpty()} ${json.text("last_name").orEmpty()}".trim()
    val surgery get() = json.text("procedure_type")
    val surgeryDate get() = json.text("surgery_date")?.substringBefore('T')
    val age: Int? get() = try { Period.between(LocalDate.parse(json.text("dob")!!.substringBefore('T')), LocalDate.now()).years } catch (_: Exception) { null }
    /** The leg in the website's plan, null when it names none or both. */
    val planLeg get() = when (json.text("side")) { "left" -> Leg.Left; "right" -> Leg.Right; else -> null }
}

/** An opened file. [kept] is what stays on the phone, encrypted; the medical history is only ever in memory. */
class PatientFile(val patient: Patient, val kept: JSONObject, val fresh: Boolean, val medical: List<Pair<String, String>>, val site: List<JSONObject>) {
    val settings: JSONObject? get() = kept.optJSONObject("settings")
    val leg get() = settings?.text("main_leg")?.let(Leg::valueOf)
    val limit get() = settings?.number("safety_limit")
    val wrongLink get() = kept.optBoolean("wrong_link")
    val syncedAt get() = kept.text("synced_at")
    /** Sessions and readings of every device, newest first. */
    val rows get() = kept.rows("rows")
    val canMeasure get() = !wrongLink && leg != null && limit != null
}

/**
 * The doctor's account on this phone: signing in, the PIN, the patients, and everything that waits to be uploaded.
 * One for the whole app: the screens and the background upload use the same. Calls that need the internet block.
 */
class Clinic(private val folder: File, private val vault: Vault, val web: Web, private val now: () -> Long = System::currentTimeMillis) {
    enum class State { SignedOut, NeedsCode, Locked, SignedIn }

    @Volatile var state = State.SignedOut
        private set
    @Volatile private var doctor: JSONObject? = null
    private var touched = 0L
    private val phoneFile = File(folder, "phone.dat")
    private val phone: JSONObject = vault.read(phoneFile, "phone") ?: JSONObject().put("id", UUID.randomUUID().toString()).also { vault.write(phoneFile, it, "phone") }

    init {
        doctor = phone.text("doctor")?.let(::readDoctor)?.takeUnless { it.optBoolean("signed_out", true) }
        // After a restart the PIN opens it again; without a PIN the doctor signs in. Uploads go on either way.
        if (doctor?.has("pin") == true && !tooOld()) state = State.Locked
    }

    private fun home(id: String) = File(folder, MessageDigest.getInstance("SHA-256").digest(id.toByteArray()).take(12).joinToString("") { "%02x".format(it) })
    private fun readDoctor(id: String) = vault.read(File(home(id), "doctor.dat"), id)
    private fun save(d: JSONObject) = vault.write(File(home(d.getString("id")), "doctor.dat"), d, d.getString("id"))
    private fun mine(): JSONObject = doctor ?: throw Trouble(R.string.sign_in_again)

    val doctorName get() = doctor?.text("name").orEmpty()
    val hasPin get() = doctor?.has("pin") == true
    /** This phone has its own key for uploading. False: the doctor has to sign in with the email again. */
    val connected get() = doctor?.has("token") == true
    /** The website lets a doctor connect a few devices only, and they are used up. */
    @Volatile var tooManyDevices = false
        private set

    // ---- account ----

    /** 12 hours after signing in, or when the phone's clock was turned back. */
    private fun tooOld(): Boolean {
        val d = doctor ?: return true
        return now() - d.getLong("signed_in") > OFFLINE || now() < d.getLong("last_seen") - 5 * MINUTE
    }

    @Synchronized fun touch() {
        touched = now()
        val d = doctor ?: return
        if (state == State.SignedIn && touched - d.getLong("last_seen") > 5 * MINUTE) save(d.put("last_seen", touched))
    }

    /** Call often, never while measuring: 30 quiet minutes lock, 12 hours sign out. */
    @Synchronized fun check() {
        if (state == State.SignedIn || state == State.Locked) {
            if (tooOld()) { web.forgetCookie(); state = State.SignedOut }
            else if (state == State.SignedIn && now() - touched > QUIET) lock()
        }
    }

    @Synchronized fun lock() {
        if (state != State.SignedIn) return
        if (!hasPin) web.forgetCookie()
        state = if (hasPin) State.Locked else State.SignedOut
    }

    fun signIn(email: String, password: String) {
        if (!web.ready) throw Trouble(R.string.no_address)
        web.forgetCookie()
        val a = web.site("POST", "/api/auth/login", JSONObject().put("email", email.trim()).put("password", password))
        if (a.status == 401) throw Trouble(R.string.wrong_password)
        if (a.status == 403) throw Trouble(R.string.not_active)
        if (a.status == 423) throw Trouble(R.string.account_locked)
        a.orTrouble()
        if (!web.hasCookie) throw Trouble(R.string.refused)
        if (a.body.optBoolean("mfa_required")) state = State.NeedsCode else enter()
    }

    fun enterCode(code: String) {
        val a = web.site("POST", "/api/auth/mfa", JSONObject().put("code", code.digits()))
        if (a.status == 401) throw Trouble(R.string.wrong_code)
        a.orTrouble()
        enter()
    }

    private fun enter() {
        state = State.SignedOut
        val user = web.site("GET", "/api/me").orTrouble().body.getJSONObject("user")
        if (user.text("role") != "physio") {
            web.site("POST", "/api/auth/logout", JSONObject())
            web.forgetCookie()
            throw Trouble(R.string.only_physio)
        }
        val id = user.getString("id")
        synchronized(this) {
            val d = readDoctor(id) ?: JSONObject().put("id", id)
            d.put("name", "Dr ${user.text("first_name").orEmpty()} ${user.text("last_name").orEmpty()}".trim())
                .put("signed_in", now()).put("last_seen", now()).put("signed_out", false).put("pin_tries", 0)
            save(d)
            if (phone.text("doctor") != id) vault.write(phoneFile, phone.put("doctor", id), "phone")
            doctor = d
            touched = now()
        }
        connect()
        state = State.SignedIn
        try { refresh() } catch (_: Trouble) { } // the saved list will do
    }

    /** A key of this phone's own, once per doctor: uploads work with it when the website's sign-in has ended. */
    private fun connect() {
        val d = mine()
        d.text("token")?.let { token ->
            if (web.knee("GET", "/v1/me", token, phone.getString("id"), d.getString("id")).status != 401) return
        }
        d.remove("token") // disconnected on the website
        val code = web.site("POST", "/api/physio/ar/pair", JSONObject())
        tooManyDevices = code.status == 400
        val pair = if (!code.ok) code else web.site("POST", "/api/ar/pair",
            JSONObject().put("code", code.body.opt("code")).put("device_name", Build.MODEL ?: "Phone"), withCookie = false)
        pair.body.text("token")?.takeIf { pair.ok }?.let { d.put("token", it) }
        synchronized(this) { save(d) }
    }

    fun signOut() {
        val cookie = web.hasCookie
        synchronized(this) {
            doctor?.let { save(it.put("signed_out", true)) }
            doctor = null
            state = State.SignedOut
        }
        if (cookie) web.site("POST", "/api/auth/logout", JSONObject())
        web.forgetCookie()
    }

    private fun slow(pin: String, salt: ByteArray) = Base64.encodeToString(
        SecretKeyFactory.getInstance("PBKDF2WithHmacSHA256").generateSecret(PBEKeySpec(pin.toCharArray(), salt, 100_000, 256)).encoded, Base64.NO_WRAP)

    /** An Arabic keyboard types ١٢٣ for 123. */
    private fun String.digits() = trim().map { if (it.isDigit()) it.digitToInt().toString() else it.toString() }.joinToString("")

    fun setPin(typed: String) {
        val pin = typed.digits()
        if (state != State.SignedIn) throw Trouble(R.string.sign_in_again)
        if (!Regex("[0-9]{4,12}").matches(pin)) throw Trouble(R.string.pin_digits)
        if (pin.toSet().size == 1 || pin in "0123456789" || pin in "9876543210") throw Trouble(R.string.pin_easy)
        val salt = ByteArray(16).also(SecureRandom()::nextBytes)
        val hash = slow(pin, salt)
        synchronized(this) { save(mine().put("pin", hash).put("salt", Base64.encodeToString(salt, Base64.NO_WRAP)).put("pin_tries", 0)) }
    }

    @Synchronized fun unlock(pin: String) {
        check()
        if (state != State.Locked) throw Trouble(R.string.sign_in_again)
        val d = mine()
        val tries = d.optInt("pin_tries") + 1
        save(d.put("pin_tries", tries)) // counted first, so closing the app gives no free try
        if (slow(pin.digits(), Base64.decode(d.getString("salt"), Base64.NO_WRAP)) != d.getString("pin")) {
            if (tries < PIN_TRIES) throw Trouble(R.string.wrong_pin, PIN_TRIES - tries)
            d.remove("pin")
            d.remove("salt")
            save(d.put("signed_out", true))
            web.forgetCookie()
            doctor = null
            state = State.SignedOut
            throw Trouble(R.string.pin_used_up)
        }
        save(d.put("pin_tries", 0).put("last_seen", now()))
        touched = now()
        state = State.SignedIn
    }

    // ---- patients ----

    val patients get() = if (state == State.SignedIn) doctor?.rows("patients").orEmpty().map(::Patient) else emptyList()

    private fun asDoctor(method: String, path: String, body: JSONObject? = null): Answer {
        if (!web.hasCookie) return Answer(401)
        return web.site(method, path, body).also { if (it.status == 401) web.forgetCookie() }
    }

    fun refresh() {
        val d = mine()
        val list = asDoctor("GET", "/api/physio/patients").orTrouble().body.rows("patients")
        synchronized(this) {
            d.put("patients", JSONArray(list))
            save(d)
            // Files of patients who are no longer this doctor's go, unless something still waits.
            val ids = list.map { it.getString("id") } + queue().map { it.json.getString("patient") }
            File(home(d.getString("id")), "patients").listFiles().orEmpty().forEach { f -> if (ids.none { fileOf(it).name in f.name }) f.delete() }
        }
    }

    fun add(code: String) {
        if (code.isBlank()) throw Trouble(R.string.code_needed)
        val a = asDoctor("POST", "/api/physio/link", JSONObject().put("code", code.trim()))
        if (a.status == 404) throw Trouble(R.string.code_unknown)
        a.orTrouble()
        refresh()
    }

    private fun fileOf(patient: String) = File(home(mine().getString("id")), "patients/$patient.dat")
    private fun kept(patient: String) = vault.read(fileOf(patient), mine().getString("id")) ?: JSONObject()
    private fun keep(patient: String, data: JSONObject) = vault.write(fileOf(patient), data, mine().getString("id"))

    /** What the phone has, without the internet. */
    @Synchronized fun saved(id: String): PatientFile {
        val p = patients.find { it.id == id } ?: throw Trouble(R.string.no_access)
        return PatientFile(p, withWaiting(id, kept(id)), false, emptyList(), emptyList())
    }

    /** Opens the file: the website's details, every device's sessions, the training settings and the link check. */
    fun open(id: String): PatientFile {
        val d = mine()
        val before = saved(id)
        val a = asDoctor("GET", "/api/physio/patients/$id")
        if (a.status == 403 || a.status == 404) throw Trouble(R.string.no_access)
        if (!a.ok) return before
        val details = a.body.optJSONObject("patient") ?: JSONObject()
        val plan = a.body.optJSONObject("summary")?.optJSONObject("plan") ?: JSONObject()

        // The website must read this patient's own rows; another id there would bring in somebody else's.
        var linked = a.body.optJSONObject("rehab")?.text("rehab_id")
        if (linked == null) {
            val link = asDoctor("POST", "/api/physio/patients/$id/rehab", JSONObject().put("rehab_id", id))
            linked = if (link.ok) id else if (link.status == 400) "" else null // 400: the id is used for somebody else
        }
        val waiting = asDoctor("GET", "/api/physio/vr").body.rows("items").filter { it.text("patient_id") == id }.onEach { it.put("state", "waiting") }
        val site = (waiting + a.body.rows("metrics").onEach { it.put("state", "confirmed") }).sortedByDescending { it.text("recorded_at") }
        // Nothing is sent between asking and keeping the answer, or an older answer would hide what was just sent.
        synchronized(wire) {
            val server = d.text("token")?.let { web.knee("GET", "/v1/patients/$id", it, phone.getString("id"), d.getString("id")) } ?: Answer(401)
            return keep(id, d, a.body, details, plan, linked, server, site)
        }
    }

    @Synchronized private fun keep(id: String, d: JSONObject, profile: JSONObject, details: JSONObject, plan: JSONObject, linked: String?, server: Answer, site: List<JSONObject>): PatientFile {
        if (doctor !== d) throw Trouble(R.string.sign_in_again)
        val data = kept(id)
        data.put("phone", profile.optJSONObject("user")?.text("phone")).put("height", details.number("height_cm")).put("weight", details.number("weight_kg"))
            .put("plan", plan.text("notes")).put("goal", plan.number("rom_goal"))
        if (linked != null) data.put("wrong_link", linked != id) // no answer: what was known stays
        if (server.ok) {
            val rows = server.body.rows("sessions").onEach { it.put("path", "sessions") } + server.body.rows("readings").onEach { it.put("path", "readings") }
            data.put("rows", JSONArray(rows)).put("settings", server.body.optJSONObject("settings")).put("synced_at", stamp(Instant.ofEpochMilli(now())))
        }
        keep(id, data)
        val medical = details.optJSONObject("medical")?.let { m ->
            m.keys().asSequence().filter { !m.isNull(it) }.map { name ->
                name.replace('_', ' ') to (m.optJSONArray(name)?.let { l -> (0 until l.length()).joinToString(", ") { l.get(it).toString() } } ?: m.get(name).toString())
            }.filter { it.second.isNotEmpty() }.toList()
        }.orEmpty()
        return PatientFile(saved(id).patient, withWaiting(id, data), server.ok, medical, site)
    }

    /** Puts what this phone has not finished sending into the rows: readings, cancels and moves. */
    private fun withWaiting(id: String, data: JSONObject): JSONObject {
        val copy = JSONObject(data.toString())
        val rows = copy.rows("rows").associateBy { it.getString("id") }.toMutableMap()
        val stuck = mutableSetOf<String>() // the reading itself was not accepted: what came after it did not happen
        for (item in queue()) {
            val body = item.json.getJSONObject("body")
            val about = item.json.getString("about")
            if (about in stuck) continue
            if (item.json.getString("kind") == "reading" && item.state != WAITING) stuck += about
            when (item.json.getString("kind")) {
                "reading" -> if (item.json.getString("patient") == id && about !in rows)
                    rows[about] = JSONObject(body.toString()).put("path", "readings").put("here", item.state)
                "void" -> rows[about]?.let { if (item.state == WAITING && it.isNull("void_reason")) it.put("void_reason", body.getString("reason")) }
                "move" -> rows[about]?.let { if (item.state == WAITING && it.isNull("void_reason")) it.put("void_reason", "moved: " + body.getString("reason")) }
            }
            rows[about]?.put("here", item.state)
        }
        return copy.put("rows", JSONArray(rows.values.sortedByDescending { it.text("started_at") }))
    }

    /** One session or reading with its curve and repetitions. */
    fun details(row: JSONObject): JSONObject {
        if (row.has("samples")) return row
        val d = mine()
        val token = d.text("token") ?: throw Trouble(R.string.not_connected)
        return web.knee("GET", "/v1/${row.getString("path")}/${row.getString("id")}", token, phone.getString("id"), d.getString("id")).orTrouble().body
    }

    // ---- what waits to be uploaded ----

    class Item(val file: File, val json: JSONObject) {
        val state: String get() = json.getString("state")
    }

    private fun queueFolder() = File(home(mine().getString("id")), "queue")

    @Synchronized private fun queue(): List<Item> {
        val d = doctor ?: return emptyList()
        return names().mapNotNull { name -> File(queueFolder(), name).let { f -> vault.read(f, d.getString("id"))?.let { Item(f, it) } } }
    }

    private fun save(item: Item) = vault.write(item.file, item.json, mine().getString("id"))

    @Synchronized private fun enqueue(kind: String, patient: String, about: String, path: String, body: JSONObject) {
        val last = queueFolder().list().orEmpty().maxOrNull()?.substringBefore('.')?.toLongOrNull() ?: 0
        val file = File(queueFolder(), "%019d.item".format(maxOf(now() * 1000, last + 1)))
        save(Item(file, JSONObject().put("kind", kind).put("patient", patient).put("about", about).put("path", path).put("body", body).put("state", WAITING)))
    }

    private fun JSONObject.signed() = put("doctor_id", mine().getString("id")).put("doctor_name", doctorName)

    // A finished measurement stays in a file of its own until the doctor saves or discards it.

    private fun draftFile() = File(home(mine().getString("id")), "draft.dat")
    val draft: JSONObject? get() = doctor?.takeIf { state == State.SignedIn }?.let { vault.read(draftFile(), it.getString("id")) }
    fun draftOf(reading: Reading, file: PatientFile, text: String): JSONObject =
        JSONObject().put("patient", file.patient.id).put("text", text).put("body", bodyOf(reading, file))
    @Synchronized fun hold(draft: JSONObject) = vault.write(draftFile(), draft, mine().getString("id"))
    @Synchronized fun dropDraft() { for (end in listOf("", ".bak", ".new")) File(draftFile().path + end).delete() }
    @Synchronized fun save(draft: JSONObject, pain: Int?) {
        val body = draft.getJSONObject("body").put("pain", pain ?: JSONObject.NULL)
        enqueue("reading", draft.getString("patient"), body.getString("id"), "/v1/readings", body)
        dropDraft()
    }

    fun save(reading: Reading, file: PatientFile) = save(draftOf(reading, file, ""), reading.pain)

    private fun bodyOf(reading: Reading, file: PatientFile): JSONObject =
        reading.toJson().put("patient_id", file.patient.id).put("treated_leg", file.leg!!.name).put("safety_limit", file.limit)
            .put("settings_version", file.settings!!.opt("version")).put("device_name", Build.MODEL ?: "Phone").put("app_version", BuildConfig.VERSION_NAME).signed()

    /** A reading the server did not accept: it is only on this phone, so it is changed here. */
    private fun notAccepted(id: String) = queue().find { it.json.getString("kind") == "reading" && it.json.getString("about") == id && it.state != WAITING }
    private fun forget(id: String) = queue().filter { it.json.getString("about") == id }.asReversed().forEach { it.file.delete() }

    @Synchronized fun cancel(patient: String, row: JSONObject, reason: String) {
        if (reason.trim().length < 3) throw Trouble(R.string.reason_needed)
        val id = row.getString("id")
        notAccepted(id)?.let {
            val data = kept(patient)
            val gone = JSONObject(it.json.getJSONObject("body").toString()).put("path", "readings").put("void_reason", reason.trim()).apply { remove("samples") }
            keep(patient, data.put("rows", JSONArray(data.rows("rows").filter { r -> r.getString("id") != id } + gone)))
            forget(id)
            return
        }
        enqueue("void", patient, row.getString("id"), "/v1/${row.getString("path")}/${row.getString("id")}/void", JSONObject().put("reason", reason.trim()).signed())
    }

    @Synchronized fun move(patient: String, row: JSONObject, to: String, reason: String) {
        if (reason.trim().length < 3) throw Trouble(R.string.reason_needed)
        notAccepted(row.getString("id"))?.let {
            val right = saved(to)
            if (right.leg == null || right.limit == null) throw Trouble(R.string.open_first)
            val body = JSONObject(it.json.getJSONObject("body").toString()).put("id", UUID.randomUUID().toString()).put("patient_id", to)
                .put("treated_leg", right.leg!!.name).put("safety_limit", right.limit).put("settings_version", right.settings!!.opt("version")).signed()
            enqueue("reading", to, body.getString("id"), "/v1/readings", body)
            forget(row.getString("id"))
            return
        }
        enqueue("move", patient, row.getString("id"), "/v1/${row.getString("path")}/${row.getString("id")}/move",
            JSONObject().put("to_patient", to).put("new_id", UUID.randomUUID().toString()).put("reason", reason.trim()).signed())
    }

    /** How many wait, and how many were not accepted. */
    fun counts(): Pair<Int, Int> = queue().partition { it.state == WAITING }.let { it.first.size to it.second.size + unreadable() }

    /** Never "all uploaded" while a waiting file does not open. */
    private fun unreadable() = if (doctor == null) 0 else names().size - queue().size
    private fun names() = queueFolder().list().orEmpty().map { it.removeSuffix(".bak").removeSuffix(".new") }.filter { it.endsWith(".item") }.toSortedSet()

    /** The doctor asks again for what was not accepted. */
    @Synchronized fun retryRefused() = queue().filter { it.state == REFUSED || it.state == NO_ACCESS }.forEach { it.json.put("state", WAITING); save(it) }

    private val sending = Any()
    private val wire = Any()

    /** Sends what waits, in order. One refused item never stops the rest. False = try again later. */
    fun send(stopped: () -> Boolean = { false }): Boolean = synchronized(sending) {
        val d = doctor ?: return true
        val held = mutableSetOf<String>() // things with an earlier item that is not through
        for (item in queue()) {
            if (stopped()) return false
            if (doctor !== d) return true
            val about = item.json.getString("about")
            if (item.state != WAITING || about in held) { held += about; continue }
            val token = d.text("token") ?: return true
            synchronized(wire) {
                val a = web.knee("POST", item.json.getString("path"), token, phone.getString("id"), d.getString("id"), item.json.getJSONObject("body"))
                synchronized(this) {
                    if (doctor !== d) return true
                    val state = when (a.status) {
                        in 200..299 -> SAVED
                        400, 404, 413 -> REFUSED
                        403 -> NO_ACCESS
                        409 -> CONFLICT
                        401 -> { // disconnected on the website: signing in again connects it
                            d.remove("token")
                            save(d)
                            return true
                        }
                        else -> return false
                    }
                    if (state == SAVED) finished(item) else {
                        save(Item(item.file, item.json.put("state", state)))
                        held += about
                    }
                }
            }
        }
        return true
    }

    /** It is on the server: remember it in the saved copy (without the curve), then the item can go. */
    private fun finished(item: Item) {
        val patient = item.json.getString("patient")
        val body = item.json.getJSONObject("body")
        val about = item.json.getString("about")
        val kind = item.json.getString("kind")
        val data = kept(patient)
        val rows = data.rows("rows").toMutableList()
        if (kind == "reading") rows += JSONObject(body.toString()).put("path", "readings").apply { remove("samples") }
        else rows.find { it.getString("id") == about }?.put("void_reason", (if (kind == "move") "moved: " else "") + body.getString("reason"))
        keep(patient, data.put("rows", JSONArray(rows.associateBy { it.getString("id") }.values)))
        item.file.delete()
    }

    companion object {
        const val WAITING = "waiting"
        private const val SAVED = "saved"
        const val REFUSED = "refused"
        const val NO_ACCESS = "no_access"
        const val CONFLICT = "conflict"
        private const val MINUTE = 60_000L
        private const val QUIET = 30 * MINUTE
        private const val OFFLINE = 12 * 60 * MINUTE
        private const val PIN_TRIES = 5

        /** Tests put their own here. */
        var make: (Context) -> Clinic = { Clinic(File(it.filesDir, "moalejii"), Vault(Vault.phoneKey()), Web(BuildConfig.MOALEJII_URL, BuildConfig.KNEE_URL)) }
        private var one: Clinic? = null

        @Synchronized fun get(context: Context) = one ?: make(context.applicationContext).also { one = it }
        @Synchronized fun forget() { one = null }
    }
}
