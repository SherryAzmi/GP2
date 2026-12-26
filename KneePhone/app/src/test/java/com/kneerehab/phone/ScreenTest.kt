package com.kneerehab.phone

import android.app.AlertDialog
import android.graphics.Bitmap
import android.graphics.Canvas
import android.view.View
import android.view.View.MeasureSpec.EXACTLY
import android.view.View.MeasureSpec.UNSPECIFIED
import android.view.View.MeasureSpec.makeMeasureSpec
import android.view.ViewGroup
import android.widget.Button
import android.widget.EditText
import android.widget.TextView
import androidx.core.view.descendants
import androidx.test.core.app.ActivityScenario
import androidx.test.core.app.ApplicationProvider
import androidx.work.testing.WorkManagerTestInitHelper
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config
import org.robolectric.shadows.ShadowDialog
import org.robolectric.shadows.ShadowLooper
import java.io.File
import java.util.concurrent.ExecutorService

@RunWith(RobolectricTestRunner::class)
class ScreenTest {
    @get:Rule val folder = TemporaryFolder()
    private val fake = FakeServer().apply { sessions = SESSIONS }

    @After fun stop() {
        fake.server.shutdown()
        Clinic.forget()
    }

    @Test @Config(qualifiers = "ar-w400dp-h860dp-xhdpi") fun arabic() = walk("ar")

    @Test @Config(qualifiers = "en-w400dp-h860dp-xhdpi") fun english() = walk("en")

    @Test @Config(qualifiers = "ar-w400dp-h860dp-night-xhdpi") fun arabicDark() = walk("ar_dark")

    @Test @Config(qualifiers = "ar-w800dp-h360dp-land-xhdpi") fun arabicOnItsSide() = walk("ar_side")

    @Test @Config(qualifiers = "ar-w360dp-h640dp-xhdpi") fun arabicSmallPhoneBigLetters() {
        RuntimeEnvironment.setFontScale(1.3f)
        walk("ar_small")
    }

    private lateinit var screen: MainActivity
    private lateinit var name: String

    /** Waits for the internet thread and shows what it brought. */
    private fun settle() {
        val worker = MainActivity::class.java.getDeclaredField("worker").apply { isAccessible = true }.get(screen) as ExecutorService
        repeat(3) {
            worker.submit {}.get()
            ShadowLooper.idleMainLooper()
        }
    }

    private fun photo(view: View, step: String) {
        view.viewTreeObserver.dispatchOnPreDraw() // what the phone does before drawing: puts typed text in place
        val bitmap = Bitmap.createBitmap(view.width, view.height, Bitmap.Config.ARGB_8888)
        view.draw(Canvas(bitmap))
        keep(bitmap, "${name}_$step")
    }

    /** The whole page, also what has to be scrolled to. */
    private fun page(step: String) {
        val decor = screen.window.decorView
        val (width, height) = decor.width to decor.height
        val page = screen.findViewById<View>(R.id.page)
        page.measure(makeMeasureSpec(page.width, EXACTLY), makeMeasureSpec(0, UNSPECIFIED))
        lay(width, maxOf(height, height - screen.findViewById<View>(R.id.scroll).height + page.measuredHeight))
        photo(decor, step)
        for (text in (page as ViewGroup).descendants.filterIsInstance<TextView>()) if (text.isShown && text.layout != null)
            assertTrue("'${text.text}' is cut off", text.layout.height <= text.height - text.compoundPaddingTop - text.compoundPaddingBottom + 1)
        lay(width, height)
    }

    private fun lay(width: Int, height: Int) = screen.window.decorView.let {
        it.measure(makeMeasureSpec(width, EXACTLY), makeMeasureSpec(height, EXACTLY))
        it.layout(0, 0, width, height)
    }

    private fun all() = screen.findViewById<ViewGroup>(R.id.page).descendants
    private fun fields() = all().filterIsInstance<EditText>().toList()
    private fun button(text: Int) = all().filterIsInstance<Button>().first { it.text.toString() == screen.getString(text) }
    private fun press(text: Int) { button(text).performClick(); settle() }
    private fun row(text: String) { all().first { it.isClickable && it is ViewGroup && it.descendants.any { t -> t is TextView && text in t.text } }.performClick(); settle() }
    private fun dialog(step: String) = (ShadowDialog.getLatestDialog() as AlertDialog).also { ShadowLooper.idleMainLooper(); photo(it.window!!.decorView, step) }

    private fun walk(name: String) {
        this.name = name
        val context = ApplicationProvider.getApplicationContext<android.content.Context>()
        WorkManagerTestInitHelper.initializeTestWorkManager(context)
        val clinic = Clinic(folder.root, Vault(testKey), fake.web())
        Clinic.forget()
        Clinic.make = { clinic }
        File(context.filesDir, "readings").mkdirs()
        File(context.filesDir, "readings/1_a.waiting").writeText("""{"patient_id":"P001","taken_at":"2026-12-01T10:00:00Z","leg":"Left","max_bend":88.5,"min_bend":4}""")
        ActivityScenario.launch(MainActivity::class.java).use { scenario ->
            scenario.onActivity { screen ->
                this.screen = screen
                fields()[0].setText("sara@example.test")
                fields()[1].setText("wrong")
                press(R.string.sign_in)
                assertEquals("", fields()[1].text.toString())
                page("01_sign_in")
                fake.mfa = true
                fields()[1].setText("right")
                press(R.string.sign_in)
                page("02_code")
                fields()[0].setText("123456")
                press(R.string.go_on)
                page("03_new_pin")
                fields().forEach { it.setText("2580") }
                press(R.string.pin_save)
                page("04_patients")
                fields()[0].setText("ahmad")
                assertFalse(all().any { it is TextView && "Abdulrahman" in it.text })

                row("Ahmad")
                page("05_file")
                assertFalse(all().any { it is TextView && "Penicillin" in it.text }) // only when asked for
                press(R.string.medical_show)
                assertTrue(all().any { it is TextView && "Penicillin" in it.text })
                row("71")
                page("06_session")
                screen.findViewById<View>(R.id.back).performClick()
                settle()

                press(R.string.measure)
                val sure = dialog("07_right_patient")
                assertTrue("Ahmad" in sure.findViewById<TextView>(android.R.id.message)!!.text)
                sure.getButton(AlertDialog.BUTTON_POSITIVE).performClick()
                ShadowLooper.idleMainLooper()
                val record = screen.findViewById<Button>(R.id.record)
                assertFalse(record.isEnabled) // no camera permission yet
                lay(screen.window.decorView.width, screen.window.decorView.height)
                photo(screen.window.decorView, "07b_needs_camera")
                record.isEnabled = true
                for (id in listOf(R.id.choices, R.id.hint)) screen.findViewById<View>(id).visibility = View.VISIBLE
                screen.findViewById<View>(R.id.allow_camera).visibility = View.GONE
                lay(screen.window.decorView.width, screen.window.decorView.height)
                photo(screen.window.decorView, "08_choices")
                screen.findViewById<View>(R.id.bend_only).performClick()
                record.performClick()
                val field = MainActivity::class.java.getDeclaredField("recording").apply { isAccessible = true }
                val running = field.get(screen) as Recording
                assertEquals(Leg.Right to Movement.Bend, running.leg to running.movement)
                val now = android.os.SystemClock.elapsedRealtime() / 1000.0
                val pose = body(20.0, 105.0)
                val picture = Privacy().hide(Frame(1280, 720, IntArray(1280 * 720) { 0xFF607080.toInt() }), pose, 0.0)
                for (i in 0..60) running.add(now + i / 30.0, 47.0 + i)
                screen.showLook(picture, pose, Leg.Right, 107.0, running, now + 2)
                assertEquals(View.VISIBLE, screen.findViewById<View>(R.id.alarm).visibility)
                assertTrue("107°" in screen.findViewById<TextView>(R.id.bend).text)
                lay(screen.window.decorView.width, screen.window.decorView.height)
                photo(screen.window.decorView, "09_over_the_limit")
                record.performClick()
                val question = dialog("10_save")
                (question.window!!.decorView as ViewGroup).descendants.filterIsInstance<Button>().first { it.text.toString() == "4" }.performClick()
                question.getButton(AlertDialog.BUTTON_POSITIVE).performClick()
                settle()
                clinic.send()
                val sent = fake.saved.values.single()
                assertEquals(4, sent.getInt("pain"))
                assertTrue(sent.getBoolean("over_limit") && sent.isNull("straightest"))

                screen.findViewById<View>(R.id.back).performClick()
                settle()
                assertTrue(all().any { it is TextView && screen.getString(R.string.phone_reading) in it.text && "·" in it.text })
                screen.findViewById<View>(R.id.account).performClick()
                val account = dialog("11_account")
                account.listView.performItemClick(null, 2, 0)
                ShadowLooper.idleMainLooper()
                page("12_old")
                assertTrue(all().any { it is TextView && "P001" in it.text })

                screen.findViewById<View>(R.id.account).performClick()
                clinic.lock()
                screen.showPlace()
                page("13_locked")
                assertFalse("a dialog must not stay over the lock", ShadowDialog.getLatestDialog().isShowing)
                assertFalse(all().any { it is TextView && "Ahmad" in it.text })
                fields()[0].setText("2580")
                press(R.string.open)
                assertEquals(Clinic.State.SignedIn, clinic.state)
            }
        }
    }
}
