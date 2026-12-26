package com.kneerehab.phone

import android.app.AlertDialog
import android.graphics.Typeface
import android.text.InputType
import android.text.TextWatcher
import android.view.Gravity
import android.view.View
import android.view.ViewGroup.LayoutParams.MATCH_PARENT
import android.view.ViewGroup.LayoutParams.WRAP_CONTENT
import android.view.inputmethod.EditorInfo
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.TextView
import org.json.JSONArray
import org.json.JSONObject
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale
import kotlin.math.roundToInt

/** Every page except measuring: signing in, the patients, a patient's file, one session. */
class Pages(private val screen: MainActivity, private val page: LinearLayout) {
    private val clinic get() = screen.clinic
    private fun dp(size: Int) = (size * screen.resources.displayMetrics.density).roundToInt()
    private fun say(id: Int, vararg values: Any) = screen.getString(id, *values)

    // ---- parts ----

    private fun LinearLayout.label(text: CharSequence, size: Float = 15f, colour: Int = R.color.text, bold: Boolean = false, top: Int = 0, middle: Boolean = false) =
        TextView(screen).also {
            it.text = text
            it.textSize = size
            it.setTextColor(screen.getColor(colour))
            it.typeface = Typeface.create(screen.resources.getFont(R.font.readex), if (bold) Typeface.BOLD else Typeface.NORMAL)
            if (middle) it.gravity = Gravity.CENTER else it.textAlignment = View.TEXT_ALIGNMENT_VIEW_START
            addView(it, LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT).apply { topMargin = dp(top) })
        }

    private fun LinearLayout.fact(name: Int, value: String?) = label("${say(name)}: ${value?.let { "\u2068$it\u2069" } ?: "–"}", 14f, top = 4)

    private fun LinearLayout.button(text: CharSequence, strong: Boolean = false, top: Int = 10, click: (Button) -> Unit) =
        Button(screen, null, 0, if (strong) R.style.Button else R.style.Quiet).also {
            it.text = text
            if (strong) { it.setBackgroundResource(R.drawable.button_start); it.setTextColor(screen.getColor(R.color.on_fill)) }
            it.setOnClickListener { _ -> click(it) }
            addView(it, LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT).apply { topMargin = dp(top) })
        }

    private fun LinearLayout.field(hint: Int, type: Int, top: Int = 10, leftToRight: Boolean = false) = EditText(screen).also {
        it.setHint(hint)
        it.contentDescription = say(hint)
        it.inputType = type
        it.typeface = screen.resources.getFont(R.font.readex) // a password field takes its own font otherwise
        it.textSize = 15f
        it.setBackgroundResource(R.drawable.field)
        it.setPadding(dp(12), dp(10), dp(12), dp(10))
        it.minHeight = dp(50)
        it.importantForAutofill = View.IMPORTANT_FOR_AUTOFILL_NO
        if (leftToRight) it.textDirection = View.TEXT_DIRECTION_LTR
        addView(it, LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT).apply { topMargin = dp(top) })
    }

    private fun card(title: String? = null) = LinearLayout(screen).also {
        it.orientation = LinearLayout.VERTICAL
        it.setBackgroundResource(R.drawable.card)
        it.setPadding(dp(16), dp(14), dp(16), dp(14))
        page.addView(it, LinearLayout.LayoutParams(minOf(dp(560), screen.resources.displayMetrics.widthPixels - dp(24)), WRAP_CONTENT).apply {
            bottomMargin = dp(10)
            gravity = Gravity.CENTER_HORIZONTAL
        })
        if (title != null) it.label(title, 17f, R.color.blue_deep, true)
    }

    private fun clean(middle: Boolean = false) {
        page.removeAllViews()
        page.gravity = if (middle) Gravity.CENTER else Gravity.TOP
    }

    /** A form with one green button: no second press while the first is on its way, a problem is shown under it. */
    private fun LinearLayout.send(text: Int, fields: List<EditText>, work: () -> Unit, then: () -> Unit) {
        val problem = label("", 14f, R.color.danger, true, 8)
        problem.accessibilityLiveRegion = View.ACCESSIBILITY_LIVE_REGION_POLITE
        problem.visibility = View.GONE
        val button = button(say(text), true) { button ->
            button.isEnabled = false
            button.text = say(R.string.wait)
            screen.work(work) { trouble ->
                button.isEnabled = true
                button.text = say(text)
                problem.text = trouble.orEmpty()
                problem.visibility = if (trouble == null) View.GONE else View.VISIBLE
                if (trouble == null || clinic.state == Clinic.State.SignedOut) then()
            }
        }
        fields.last().imeOptions = EditorInfo.IME_ACTION_DONE
        fields.last().setOnEditorActionListener { _, _, _ -> if (button.isEnabled) button.performClick(); true }
    }

    // ---- account ----

    private fun gate(title: String, text: Int) = card().apply {
        label(title, 22f, bold = true, middle = true)
        label(say(text), 14f, R.color.muted, top = 6, middle = true)
    }

    fun signIn(message: String? = null) {
        clean(true)
        gate(say(R.string.sign_in_title), R.string.sign_in_text).apply {
            if (message != null) label(message, 14f, R.color.danger, true, 8, true)
            val email = field(R.string.email, InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_EMAIL_ADDRESS, 14, true)
            val password = field(R.string.password, InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD, 10, true)
            send(R.string.sign_in, listOf(email, password), {
                val secret = password.text.toString()
                screen.runOnUiThread { password.text.clear() }
                clinic.signIn(email.text.toString(), secret)
            }) { if (clinic.state != Clinic.State.SignedOut) screen.showPlace() }
            label(say(R.string.sign_in_new), 12f, R.color.muted, top = 10, middle = true)
        }
    }

    fun code() {
        clean(true)
        gate(say(R.string.code_title), R.string.code_text).apply {
            val code = field(R.string.code, InputType.TYPE_CLASS_NUMBER, 14, true)
            send(R.string.go_on, listOf(code), { clinic.enterCode(code.text.toString()) }) { screen.showPlace() }
            button(say(R.string.cancel)) { screen.leave() }
        }
    }

    fun newPin(skip: () -> Unit) {
        clean(true)
        gate(say(R.string.pin_title), R.string.pin_text).apply {
            val secret = InputType.TYPE_CLASS_NUMBER or InputType.TYPE_NUMBER_VARIATION_PASSWORD
            val pin = field(R.string.pin, secret, 14, true)
            val again = field(R.string.pin_again, secret, 10, true)
            send(R.string.pin_save, listOf(pin, again), {
                if (pin.text.toString() != again.text.toString()) throw Trouble(R.string.pin_differ)
                clinic.setPin(pin.text.toString())
            }, skip)
            button(say(if (clinic.hasPin) R.string.cancel else R.string.pin_none)) { skip() }
        }
    }

    fun lock() {
        clean(true)
        gate(clinic.doctorName, R.string.locked).apply {
            val pin = field(R.string.pin, InputType.TYPE_CLASS_NUMBER or InputType.TYPE_NUMBER_VARIATION_PASSWORD, 14, true)
            var last: String? = null
            send(R.string.open, listOf(pin), {
                val typed = pin.text.toString()
                screen.runOnUiThread { pin.text.clear() }
                try { clinic.unlock(typed) } catch (e: Trouble) { last = screen.words(e); throw e }
            }) { if (clinic.state == Clinic.State.SignedOut) signIn(last) else screen.showPlace() }
            button(say(R.string.with_email)) { screen.leave() }
        }
    }

    // ---- patients ----

    fun patients() {
        clean()
        val all = clinic.patients.sortedBy { it.name.lowercase() }
        card(say(R.string.patients)).apply {
            val search = field(R.string.search, InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS)
            button(say(R.string.add)) { addPatient() }
            val list = LinearLayout(screen).apply { orientation = LinearLayout.VERTICAL }
            addView(list)
            fun show(part: String) {
                list.removeAllViews()
                val found = all.filter { part.trim().lowercase() in it.name.lowercase() }
                for (p in found) list.row(p.name, listOfNotNull(p.age?.let { say(R.string.age, it.toString()) }, p.surgery).joinToString(" · ")) { screen.openFile(p.id) }
                if (found.isEmpty()) list.label(say(if (all.isEmpty()) R.string.no_patients else R.string.no_match), 14f, R.color.muted, top = 14)
            }
            search.addTextChangedListener(object : TextWatcher {
                override fun beforeTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) = Unit
                override fun onTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) = show(s.toString())
                override fun afterTextChanged(s: android.text.Editable?) = Unit
            })
            show("")
        }
    }

    private fun LinearLayout.row(title: String, under: String, faded: Boolean = false, click: () -> Unit) {
        val row = LinearLayout(screen).apply {
            orientation = LinearLayout.VERTICAL
            setBackgroundResource(R.drawable.button_quiet)
            setPadding(dp(14), dp(10), dp(14), dp(10))
            minimumHeight = dp(52)
            gravity = Gravity.CENTER_VERTICAL
            label(title, 15f, if (faded) R.color.muted else R.color.text, true)
            if (under.isNotEmpty()) label(under, 13f, R.color.muted, top = 2)
            setOnClickListener { click() }
        }
        addView(row, LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT).apply { topMargin = dp(8) })
    }

    private fun addPatient() = ask(say(R.string.add), say(R.string.add_text), R.string.code, "MJ-", R.string.add, { clinic.add(it) }) { screen.showPlace() }

    /** A question with one line of text; stays open while there is a problem. */
    private fun ask(title: String, text: String, hint: Int, start: String, yes: Int, work: (String) -> Unit, then: () -> Unit) {
        val box = LinearLayout(screen).apply { orientation = LinearLayout.VERTICAL; setPadding(dp(22), dp(8), dp(22), 0) }
        box.label(text, 14f, R.color.muted)
        val field = box.field(hint, InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS)
        field.setText(start)
        field.setSelection(start.length)
        val dialog = screen.show(AlertDialog.Builder(screen).setTitle(title).setView(box).setPositiveButton(yes, null).setNegativeButton(R.string.close, null))
        val button = dialog.getButton(AlertDialog.BUTTON_POSITIVE)
        button.setOnClickListener {
            button.isEnabled = false
            val typed = field.text.toString()
            screen.work({ work(typed) }) { trouble ->
                button.isEnabled = true
                if (trouble != null) field.error = trouble else { dialog.dismiss(); then() }
            }
        }
    }

    // ---- a patient's file ----

    fun file(file: PatientFile, opening: Boolean) {
        clean()
        val p = file.patient
        val settings = file.settings
        card().apply {
            label(p.name, 21f, bold = true)
            p.age?.let { label(say(R.string.age, it.toString()), 14f, R.color.muted) }
            when {
                opening -> label(say(R.string.opening), 13f, R.color.muted, top = 6)
                !file.fresh -> label(say(R.string.from_copy, file.syncedAt?.let(::day) ?: say(R.string.never)), 13f, R.color.danger, true, 6)
            }
            if (file.wrongLink) label(say(R.string.wrong_link), 14f, R.color.danger, true, 8)
            else if (!file.canMeasure && !opening) label(say(R.string.no_settings), 14f, R.color.danger, true, 8)
            else if (file.leg != null && p.planLeg != null && p.planLeg != file.leg) label(say(R.string.other_plan_leg), 14f, R.color.danger, true, 8)
            fact(R.string.main_leg, file.leg?.let(screen::legName))
            fact(R.string.surgery, listOfNotNull(p.surgery, p.surgeryDate).joinToString(" · ").ifEmpty { null })
            if (settings != null) fact(R.string.training, say(R.string.training_text, screen.degrees(settings.number("comfortable_max")), screen.degrees(file.limit), screen.degrees(settings.number("extension_goal"))))
            file.kept.number("goal")?.let { fact(R.string.site_goal, screen.degrees(it)) }
            fact(R.string.phone_number, file.kept.text("phone")?.let { "\u2066$it\u2069" })
            fact(R.string.body, listOfNotNull(file.kept.number("height")?.let { say(R.string.cm, it.roundToInt().toString()) },
                file.kept.number("weight")?.let { say(R.string.kg, it.roundToInt().toString()) }).joinToString(" · ").ifEmpty { null })
            fact(R.string.plan, file.kept.text("plan"))
            if (!opening) button(say(R.string.measure), true, 14) { confirm(file) }.isEnabled = file.canMeasure
        }

        val counted = file.rows.filter { it.isNull("void_reason") && it.text("origin") == "Camera" }.reversed()
        fun line(colour: Int, name: String) = Line(screen.getColor(colour), counted.mapNotNull { row ->
            value(row, name)?.let { Instant.parse(row.getString("started_at")).epochSecond.toFloat() / 86400f to it.toFloat() }
        }, true)
        val bend = line(R.color.blue, "best_bend")
        val straight = line(R.color.coral, "straightest")
        if (bend.points.size + straight.points.size > 1) card(say(R.string.chart)).apply {
            addView(ChartView(screen, listOf(bend, straight)).apply { contentDescription = say(R.string.chart) }, LinearLayout.LayoutParams(MATCH_PARENT, dp(170)).apply { topMargin = dp(8) })
            label("● " + say(R.string.most), 13f, R.color.blue, top = 4)
            label("● " + say(R.string.straightest), 13f, R.color.coral)
        }

        card(say(R.string.history)).apply {
            for (row in file.rows.take(100)) {
                val gone = row.text("void_reason")
                val numbers = listOfNotNull(value(row, "best_bend")?.let { "${say(R.string.most)} ${screen.degrees(it)}" },
                    value(row, "straightest")?.let { "${say(R.string.straightest)} ${screen.degrees(it)}" }, row.number("pain")?.let { "${say(R.string.pain)} ${it.roundToInt()}" })
                val state = if (gone != null) say(R.string.cancelled, gone) else listOfNotNull(notCamera(row), upload(row)).joinToString(" · ")
                row("${day(row.getString("started_at"))} · ${kind(row)}", (numbers.joinToString(" · ") + "\n" + state).trim(), gone != null) { screen.openSession(file, row) }
            }
            if (file.rows.isEmpty()) label(say(R.string.history_empty), 14f, R.color.muted, top = 6)
        }

        card(say(R.string.on_site)).apply {
            if (!file.fresh) label(say(R.string.site_offline), 14f, R.color.muted, top = 6)
            else for (m in file.site.take(12)) {
                val name = when (m.text("type")) { "rom_flexion" -> say(R.string.most); "rom_extension" -> say(R.string.straightest); "vas" -> say(R.string.pain); else -> continue }
                val number = m.number("value") ?: continue
                val where = when (m.text("source")) { "vr" -> say(R.string.site_device); "ar" -> "AR"; else -> say(R.string.site_manual) }
                val sure = m.text("state") == "confirmed"
                label("${if (sure) "✓" else "…"} $name ${if (m.text("type") == "vas") number.roundToInt().toString() else screen.degrees(number)} · ${m.text("recorded_at")?.let(::day)}\n$where · ${say(if (sure) R.string.site_confirmed else R.string.site_waiting)}",
                    13f, if (sure) R.color.text else R.color.muted, top = 6)
            }
        }
        if (file.fresh) card(say(R.string.medical)).apply {
            button(say(R.string.medical_show)) { button -> // only when asked for, and never saved
                removeView(button)
                for ((name, text) in file.medical) label("$name: $text", 14f, top = 4)
                if (file.medical.isEmpty()) label(say(R.string.medical_none), 14f, R.color.muted, top = 4)
            }
        }
    }

    private fun confirm(file: PatientFile) {
        var text = say(R.string.confirm_text, file.patient.name, file.patient.age?.let { say(R.string.age, it.toString()) } ?: "–", screen.legName(file.leg!!), screen.degrees(file.limit))
        if (file.patient.planLeg != null && file.patient.planLeg != file.leg) text += "\n\n" + say(R.string.other_plan_leg)
        if (!file.fresh) text += "\n\n" + say(R.string.confirm_old, file.syncedAt?.let(::day) ?: say(R.string.never))
        screen.show(AlertDialog.Builder(screen).setTitle(R.string.confirm_title).setMessage(text)
            .setPositiveButton(R.string.confirm_yes) { _, _ -> screen.measure(file) }.setNegativeButton(R.string.no, null))
    }

    // ---- one session ----

    /** The treated leg's number: a phone reading has it itself, a game in its legs. */
    private fun value(row: JSONObject, name: String): Double? {
        if (row.getString("path") == "readings") return row.number(name).takeIf { row.text("leg") == row.text("treated_leg") || name == "pain" }
        return row.rows("legs").find { it.text("leg") == row.text("treated_leg") }?.number(name)
    }

    private fun kind(row: JSONObject) = say(if (row.getString("path") == "readings") R.string.phone_reading else when (row.text("game")) {
        "Beach" -> R.string.beach
        "Football" -> R.string.football
        else -> R.string.checkup
    })

    /** Only the camera measures a patient. */
    private fun notCamera(row: JSONObject) = when (row.text("origin")) {
        "Camera" -> null
        "Mixed" -> say(R.string.mixed)
        else -> say(R.string.simulator)
    }

    private fun upload(row: JSONObject) = say(when (row.text("here")) {
        Clinic.WAITING -> R.string.state_waiting
        Clinic.REFUSED -> R.string.state_refused
        Clinic.NO_ACCESS -> R.string.state_no_access
        Clinic.CONFLICT -> R.string.state_conflict
        else -> R.string.state_saved
    })

    fun session(file: PatientFile, row: JSONObject, whole: JSONObject?, problem: String?) {
        clean()
        card().apply {
            label(kind(row), 20f, bold = true)
            label("${file.patient.name} · ${day(row.getString("started_at"))}", 14f, R.color.muted)
            row.text("void_reason")?.let { label(say(R.string.cancelled, it), 14f, R.color.danger, true, 6) }
            if (row.optBoolean("over_limit")) label(say(R.string.over_limit_was), 14f, R.color.danger, true, 6)
            val leg = Leg.entries.find { it.name == (row.text("leg") ?: row.text("treated_leg")) }
            if (leg != null) label(screen.legName(leg), 14f, top = 4)
            val own = row.getString("path") == "readings"
            fact(R.string.most, screen.degrees(if (own) row.number("best_bend") else value(row, "best_bend")))
            fact(R.string.straightest, screen.degrees(if (own) row.number("straightest") else value(row, "straightest")))
            fact(R.string.pain, row.number("pain")?.let { "\u2066${it.roundToInt()}/10\u2069" } ?: say(R.string.not_asked))
            fact(R.string.time, row.number("duration_s")?.let(screen::clock))
            row.number("seen_percent")?.let { fact(R.string.seen, "\u2066${it.roundToInt()}%\u2069") }
            row.number("success_percent")?.let { fact(R.string.success, "\u2066${it.roundToInt()}%\u2069") }
            fact(R.string.source, listOfNotNull(notCamera(row), row.text("device_name"), row.text("doctor_name")).joinToString(" · ").ifEmpty { null })
            fact(R.string.upload, upload(row))
            if (row.text("not_sent_why") != null) label(say(R.string.not_to_site), 14f, R.color.muted, top = 4)
        }
        card(say(R.string.curve)).apply {
            if (whole == null) { label(problem ?: say(R.string.wait), 14f, R.color.muted, top = 6); return@apply }
            val points = whole.optJSONArray("samples") ?: whole.optJSONArray("curve")
            if (points == null || points.length() == 0) { label(say(R.string.no_curve), 14f, R.color.muted, top = 6); return@apply }
            fun line(colour: Int, at: Int) = Line(screen.getColor(colour), (0 until points.length()).map { i ->
                val s: JSONArray = points.getJSONArray(i)
                s.getDouble(0).toFloat() to if (at >= s.length() || s.isNull(at)) null else s.getDouble(at).toFloat()
            })
            val lines = if (whole.has("samples")) listOf(line(R.color.blue, 1)) else listOf(line(R.color.coral, 2), line(R.color.blue, 1))
            addView(ChartView(screen, lines, row.number("safety_limit")?.toFloat()).apply { contentDescription = say(R.string.curve) }, LinearLayout.LayoutParams(MATCH_PARENT, dp(170)).apply { topMargin = dp(8) })
            label("● " + say(R.string.bend_name), 13f, R.color.blue, top = 4)
            if (lines.size > 1) label("● " + say(R.string.target), 13f, R.color.coral)
            if (row.number("safety_limit") != null) label("● " + say(R.string.limit), 13f, R.color.danger)
        }
        val reps = whole?.rows("reps").orEmpty()
        if (reps.isNotEmpty()) card(say(R.string.reps)).apply {
            for (r in reps) {
                val sign = when (r.text("result")) { "cleared" -> "✓"; "missed" -> "✗"; else -> "?" }
                val movement = say(when (r.text("movement")) { "Bend" -> R.string.bend_only; "Straighten" -> R.string.straighten_only; else -> R.string.football })
                label("$sign  " + say(R.string.rep, r.optInt("n").toString(), movement, screen.degrees(r.number("target")), screen.degrees(r.number("best"))), 14f, top = 4)
            }
        }
        if (row.isNull("void_reason")) card().apply {
            val there = if (row.optBoolean("sent_to_website")) "\n" + say(R.string.site_has_it) else ""
            button(say(R.string.cancel_it), top = 0) {
                ask(say(R.string.cancel_it), say(R.string.cancel_text) + there, R.string.reason, "", R.string.cancel_it, { clinic.cancel(file.patient.id, row, it) }) { screen.changed(file.patient.id) }
            }
            button(say(R.string.move_it)) { move(file, row, there) }
        }
    }

    private fun move(file: PatientFile, row: JSONObject, there: String) {
        val others = clinic.patients.filter { it.id != file.patient.id }.sortedBy { it.name.lowercase() }
        screen.show(AlertDialog.Builder(screen).setTitle(R.string.move_it).setItems(others.map { it.name }.toTypedArray()) { _, i ->
            ask(say(R.string.move_to, others[i].name), say(R.string.move_text) + there, R.string.reason, "", R.string.move_it, { clinic.move(file.patient.id, row, others[i].id, it) }) { screen.changed(file.patient.id) }
        }.setNegativeButton(R.string.close, null))
    }

    fun old(readings: List<JSONObject>) {
        clean()
        card(say(R.string.old_readings, readings.size.toString())).apply {
            label(say(R.string.old_text), 14f, R.color.muted, top = 4)
            for (r in readings) label(say(R.string.old_line, "\u2068${r.optString("patient_id")}\u2069", screen.legName(Leg.valueOf(r.getString("leg"))), screen.degrees(r.number("max_bend")),
                screen.degrees(r.number("min_bend")), day(r.getString("taken_at"))), 14f, top = 10)
        }
    }

    companion object {
        private val DAY = DateTimeFormatter.ofPattern("dd/MM/yyyy HH:mm", Locale.ROOT)
        fun day(time: String): String = try { "\u2066${DAY.withZone(ZoneId.systemDefault()).format(Instant.parse(time))}\u2069" } catch (_: Exception) { time }
    }
}
