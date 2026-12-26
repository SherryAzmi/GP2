package com.kneerehab.phone

import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeNotNull
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import java.io.File
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.tls.HandshakeCertificates
import okhttp3.tls.HeldCertificate

@RunWith(RobolectricTestRunner::class)
class ClinicTest {
    @get:Rule val folder = TemporaryFolder()
    private val fake = FakeServer()
    private var time = 1_800_000_000_000L
    private val hour = 3_600_000L

    private fun clinic(web: Web = fake.web()) = Clinic(folder.root, Vault(testKey), web) { time }
    private fun signedIn() = clinic().apply { signIn("sara@example.test", "right") }
    private fun trouble(text: Int, work: () -> Unit) = assertEquals(text, assertThrows(Trouble::class.java) { work() }.text)

    @After fun stop() = fake.server.shutdown()

    @Test fun signingIn() {
        val clinic = clinic()
        trouble(R.string.wrong_password) { clinic.signIn("sara@example.test", "wrong") }
        assertEquals(Clinic.State.SignedOut, clinic.state)
        fake.mfa = true
        clinic.signIn("sara@example.test", "right")
        assertEquals(Clinic.State.NeedsCode, clinic.state)
        assertEquals(0, clinic.patients.size)
        trouble(R.string.wrong_code) { clinic.enterCode("000000") }
        clinic.enterCode("123456")
        assertEquals(Clinic.State.SignedIn, clinic.state)
        assertEquals("Dr Sara Khalil", clinic.doctorName)
        assertEquals(3, clinic.patients.size)
        assertTrue(clinic.connected)
    }

    @Test fun onlyPhysiotherapists() {
        fake.role = "patient"
        val clinic = clinic()
        trouble(R.string.only_physio) { clinic.signIn("a@example.test", "right") }
        assertEquals(Clinic.State.SignedOut, clinic.state)
        assertTrue("POST /api/auth/logout" in fake.asked)
        assertFalse(clinic.web.hasCookie)
    }

    @Test fun nothingReadableOnThePhone() {
        val clinic = signedIn()
        clinic.setPin("2580")
        clinic.open(AHMAD)
        clinic.save(reading(), clinic.saved(AHMAD))
        val files = folder.root.walk().filter { it.isFile }.toList()
        assertTrue(files.size >= 4)
        for (file in files) {
            val text = file.readBytes().toString(Charsets.ISO_8859_1) + file.name
            for (secret in listOf("Ahmad", "mjar_", "right", "2580", "Penicillin", "sara")) assertFalse("$secret in ${file.name}", secret in text)
        }
        // The medical history is not even in the encrypted files.
        for (file in files.filter { it.parentFile!!.name == "patients" }) assertFalse("Penicillin" in Vault(testKey).read(file, "doctor-1").toString())
        assertNull(Vault(testKey).read(files.first { it.name == "doctor.dat" }, "doctor-2"))
    }

    @Test fun thePin() {
        val clinic = signedIn()
        trouble(R.string.pin_easy) { clinic.setPin("1234") }
        trouble(R.string.pin_easy) { clinic.setPin("7777") }
        trouble(R.string.pin_digits) { clinic.setPin("12") }
        clinic.setPin("٢٥٨٠")
        time += hour / 2 + 1000
        clinic.check()
        assertEquals(Clinic.State.Locked, clinic.state)
        assertEquals(0, clinic.patients.size)
        clinic.unlock("2580")
        assertEquals(3, clinic.patients.size)
        clinic.lock()
        repeat(2) { trouble(R.string.wrong_pin) { clinic.unlock("0000") } }
        val again = clinic() // closing the app gives no new tries
        assertEquals(Clinic.State.Locked, again.state)
        repeat(2) { trouble(R.string.wrong_pin) { again.unlock("0000") } }
        trouble(R.string.pin_used_up) { again.unlock("0000") }
        assertEquals(Clinic.State.SignedOut, again.state)
        assertEquals(Clinic.State.SignedOut, clinic().state)
    }

    @Test fun twelveHoursOrAClockTurnedBack() {
        val clinic = signedIn()
        clinic.setPin("2580")
        time += 11 * hour
        assertEquals(Clinic.State.Locked, clinic().state)
        time += 2 * hour
        assertEquals(Clinic.State.SignedOut, clinic().state)
        time -= 20 * hour
        assertEquals(Clinic.State.SignedOut, clinic().state)
        clinic.check()
        assertEquals(Clinic.State.SignedOut, clinic.state)
    }

    @Test fun withoutAPinQuietMinutesSignOut() {
        val clinic = signedIn()
        time += hour
        clinic.check()
        assertEquals(Clinic.State.SignedOut, clinic.state)
        assertFalse(clinic.web.hasCookie)
    }

    @Test fun aFile() {
        fake.sessions = SESSIONS
        val file = signedIn().open(AHMAD)
        assertTrue(file.fresh && file.canMeasure)
        assertEquals(Leg.Right, file.leg)
        assertEquals(100.0, file.limit!!, 0.0)
        assertEquals(listOf("s1", "s2", "s3", "s4"), file.rows.map { it.getString("id") })
        assertEquals(listOf("allergies" to "Penicillin", "smoker" to "false"), file.medical)
        assertEquals(listOf("m1", null), file.site.map { it.text("id") }) // not Mona's
    }

    @Test fun aWrongLinkStopsMeasuring() {
        fake.linked = MONA
        val clinic = signedIn()
        assertTrue(clinic.open(AHMAD).wrongLink)
        assertFalse(clinic.saved(AHMAD).canMeasure) // also later without the internet
        fake.linked = AHMAD
        assertFalse(clinic.open(AHMAD).wrongLink)
        fake.linked = null
        assertFalse(clinic.open(AHMAD).wrongLink)
        assertTrue("POST /api/physio/patients/$AHMAD/rehab" in fake.asked)
        fake.status["/rehab"] = 400
        assertTrue(clinic.open(AHMAD).wrongLink)
        fake.status["/rehab"] = 500
        assertTrue("no answer must not clear it", clinic.open(AHMAD).wrongLink)
    }

    @Test fun withoutSettingsNothingIsMeasured() {
        fake.settings = "{}"
        assertFalse(signedIn().open(AHMAD).canMeasure)
    }

    @Test fun offlineThenUploadedOnce() {
        val clinic = signedIn()
        val file = clinic.open(AHMAD)
        fake.status["/v1/readings"] = 503
        clinic.save(reading(), file)
        assertFalse(clinic.send())
        assertEquals(1 to 0, clinic.counts())
        assertEquals(Clinic.WAITING, clinic.saved(AHMAD).rows.single().text("here"))
        fake.status.clear()
        val later = clinic() // the app was closed; the upload needs no PIN and no website sign-in
        assertEquals(1 to 0, later.counts())
        assertTrue(later.send())
        assertTrue(later.send())
        assertEquals(0 to 0, later.counts())
        assertEquals(1, fake.saved.size)
        val sent = fake.saved.values.single()
        assertEquals(AHMAD, sent.getString("patient_id"))
        assertEquals("Right", sent.getString("treated_leg"))
        assertEquals(4, sent.getInt("settings_version"))
        assertFalse("Ahmad" in sent.toString())
        clinic.signIn("sara@example.test", "right")
        assertNull(clinic.saved(AHMAD).rows.single().text("here"))
        assertEquals(1, clinic.open(AHMAD).rows.size)
    }

    @Test fun oneRefusedReadingNeverStopsTheRest() {
        val clinic = signedIn()
        val file = clinic.open(AHMAD)
        for ((status, state) in listOf(400 to Clinic.REFUSED, 413 to Clinic.REFUSED, 403 to Clinic.NO_ACCESS, 409 to Clinic.CONFLICT)) {
            fake.status["/v1/readings"] = status
            clinic.save(reading(), file)
            assertTrue(clinic.send())
            assertTrue(clinic.saved(AHMAD).rows.any { it.text("here") == state })
        }
        fake.status.clear()
        clinic.save(reading(), file)
        assertTrue(clinic.send())
        assertEquals(1, fake.saved.size)
        assertEquals(0 to 4, clinic.counts())
        clinic.retryRefused() // not the conflict: the server has something else there
        assertTrue(clinic.send())
        assertEquals(0 to 1, clinic.counts())
        assertEquals(4, fake.saved.size)
    }

    @Test fun tooManyDevices() {
        fake.status["/ar/pair"] = 400
        val clinic = signedIn()
        assertEquals(Clinic.State.SignedIn, clinic.state)
        assertTrue(clinic.tooManyDevices && !clinic.connected)
        fake.status.clear()
        clinic.signIn("sara@example.test", "right")
        assertTrue(clinic.connected && !clinic.tooManyDevices)
    }

    @Test fun disconnectedOnTheWebsite() {
        val clinic = signedIn()
        val file = clinic.open(AHMAD)
        fake.token = "mjar_two"
        clinic.save(reading(), file)
        assertTrue(clinic.send())
        assertFalse(clinic.connected)
        assertEquals(1 to 0, clinic.counts())
        clinic.signIn("sara@example.test", "right")
        assertTrue(clinic.send())
        assertEquals(0 to 0, clinic.counts())
    }

    @Test fun cancelAndMoveComeAfterTheReading() {
        val clinic = signedIn()
        val file = clinic.open(AHMAD)
        clinic.save(reading(), file)
        val row = clinic.saved(AHMAD).rows.single()
        trouble(R.string.reason_needed) { clinic.cancel(AHMAD, row, " ") }
        clinic.cancel(AHMAD, row, "Wrong leg")
        assertEquals("Wrong leg", clinic.saved(AHMAD).rows.single().text("void_reason"))
        fake.asked.clear()
        assertTrue(clinic.send())
        assertEquals(listOf("POST /v1/readings", "POST /v1/readings/${row.getString("id")}/void"), fake.asked.toList())
        assertEquals("Wrong leg", clinic.saved(AHMAD).rows.single().text("void_reason"))
        assertEquals("Wrong leg", clinic.open(AHMAD).rows.single().text("void_reason"))

        clinic.save(reading(), file)
        clinic.send()
        val second = clinic.saved(AHMAD).rows.first { it.isNull("void_reason") }
        clinic.move(AHMAD, second, MONA, "Wrong patient")
        clinic.send()
        assertEquals(MONA, fake.saved["/v1/readings/${second.getString("id")}/move"]!!.getString("to_patient"))
        assertEquals("moved: Wrong patient", clinic.saved(AHMAD).rows.first { it.getString("id") == second.getString("id") }.text("void_reason"))
    }

    @Test fun aReadingThatWasNotAcceptedCanBeCancelledOrMoved() {
        val clinic = signedIn()
        val file = clinic.open(AHMAD)
        fun row() = clinic.saved(AHMAD).rows.first { it.isNull("void_reason") }
        // A cancel that waited behind it must not look done.
        clinic.save(reading(), file)
        clinic.cancel(AHMAD, row(), "Wrong leg")
        fake.status["/v1/readings"] = 400
        clinic.send()
        assertEquals(Clinic.REFUSED, row().text("here"))
        clinic.cancel(AHMAD, row(), "Wrong leg")
        assertEquals(0 to 0, clinic.counts())
        assertEquals("Wrong leg", clinic.saved(AHMAD).rows.single().text("void_reason"))

        fake.status["/v1/readings"] = 403
        clinic.save(reading(), file)
        clinic.send()
        trouble(R.string.open_first) { clinic.move(AHMAD, row(), MONA, "Wrong patient") }
        clinic.open(MONA)
        val limit = clinic.saved(MONA).limit
        clinic.move(AHMAD, row(), MONA, "Wrong patient")
        fake.status.clear()
        clinic.send()
        assertEquals(0 to 0, clinic.counts())
        val sent = fake.saved.values.single()
        assertEquals(MONA to limit, sent.getString("patient_id") to sent.getDouble("safety_limit"))
        assertTrue(clinic.saved(AHMAD).rows.all { !it.isNull("void_reason") })
    }

    @Test fun anUnansweredReadingIsStillThere() {
        val first = signedIn()
        first.setPin("2580")
        val file = first.open(AHMAD)
        first.hold(first.draftOf(reading(), file, "90"))
        val clinic = clinic()
        assertNull(clinic.draft) // locked or signed out: nobody sees it
        clinic.unlock("2580")
        assertEquals("90", clinic.draft!!.getString("text"))
        clinic.save(clinic.draft!!, 3)
        assertNull(clinic.draft)
        assertEquals(1 to 0, clinic.counts())
        clinic.send()
        assertEquals(3, fake.saved.values.single().getInt("pain"))
        File(folder.root, "x").parentFile!!.walk().first { it.name == "queue" }.resolve("5.item").writeText("broken")
        assertEquals(0 to 1, clinic.counts())
    }

    @Test fun aRefusedCancelIsNotShownAsCancelled() {
        val clinic = signedIn()
        clinic.save(reading(), clinic.open(AHMAD))
        clinic.send()
        fake.status["/void"] = 403
        clinic.cancel(AHMAD, clinic.saved(AHMAD).rows.single(), "Wrong leg")
        clinic.send()
        val row = clinic.saved(AHMAD).rows.single()
        assertNull(row.text("void_reason"))
        assertEquals(Clinic.NO_ACCESS, row.text("here"))
    }

    @Test fun noInternet() {
        val clinic = signedIn()
        clinic.open(AHMAD)
        fake.server.shutdown()
        assertFalse(clinic.open(AHMAD).fresh)
        assertNotNull(clinic.saved(AHMAD).syncedAt)
        trouble(R.string.no_internet) { clinic.refresh() }
        assertEquals(3, clinic.patients.size)
    }

    @Test fun anUnknownCertificateIsRefused() {
        val own = HeldCertificate.Builder().addSubjectAlternativeName("localhost").build()
        MockWebServer().use { server ->
            server.useHttps(HandshakeCertificates.Builder().heldCertificate(own).build().sslSocketFactory(), false)
            server.enqueue(MockResponse().setBody("{}"))
            server.start()
            assertEquals(0, Web(server.url("").toString().trimEnd('/'), "").site("GET", "/api/me").status)
        }
    }

    @Test fun oldReadingsAreOnlyShown() {
        File(folder.root, "readings").mkdirs()
        File(folder.root, "readings/1_a.waiting").writeText("""{"patient_id":"P001"}""")
        File(folder.root, "readings/2_b.sent").writeText("broken")
        assertEquals("P001", oldReadings(folder.root).single().getString("patient_id"))
    }

    /** The real website and server code on this PC, with made-up patients. Runs when GP2_STACK names the folder of stack.json. */
    @Test fun withTheLocalWebsite() {
        val stack = System.getenv("GP2_STACK")
        assumeNotNull(stack)
        val s = JSONObject(File(stack, "stack.json").readText())
        val site = s.getString("proxy")
        val knee = s.getString("rehab")
        for (address in listOf(site, knee)) assertTrue("only ever this computer", address.startsWith("http://127.0.0.1:"))
        val row = File(s.getString("accounts")).readLines().map { l -> l.split('|').map { it.trim().trim('`') } }.first { it.size > 4 && it[3].startsWith("sara.physio") }
        time = System.currentTimeMillis()
        val clinic = clinic(Web(site, knee))
        trouble(R.string.wrong_password) { clinic.signIn(row[3], "not it") }
        clinic.signIn(row[3], row[4])
        fun leaveOne() = clinic.web.site("GET", "/api/physio/ar").body.rows("devices").first { it.text("state") == "connected" }
            .let { assertTrue(clinic.web.site("POST", "/api/physio/ar/${it.getString("id")}/revoke", JSONObject()).ok) }
        if (!clinic.connected) { // left over from earlier runs
            assertTrue(clinic.tooManyDevices)
            leaveOne()
            clinic.signIn(row[3], row[4])
        }
        assertTrue(clinic.connected)
        val id = clinic.patients.first { it.name.startsWith("Khaled") }.id
        val file = clinic.open(id)
        assertTrue(file.fresh)
        assertTrue("Unity's stack test sets the leg and limit first", file.canMeasure)
        val reading = reading(file.leg!!, Movement.Bend)
        reading.pain = 2
        clinic.save(reading, file)
        assertTrue(clinic.send())
        assertEquals(0 to 0, clinic.counts())
        val saved = clinic.open(id).rows.first { it.getString("id") == reading.id }
        assertTrue(saved.isNull("straightest"))
        assertNull(saved.text("not_sent_why"))
        assertEquals(reading.samples.size, clinic.details(saved).getJSONArray("samples").length())
        // The website fetches when the doctor opens its review page: bend and pain only, waiting for review.
        Thread.sleep(5500) // it asks at most every 5 seconds
        val sync = clinic.web.site("POST", "/api/physio/rehab/sync", JSONObject())
        assertTrue(sync.body.toString(), sync.ok)
        val mine = clinic.open(id).site.filter { it.text("recorded_at") == saved.text("site_date") }
        assertEquals(mapOf("rom_flexion" to Math.round(reading.bestBend!! * 10) / 10.0, "vas" to 2.0), mine.associate { it.text("type") to it.number("value") })
        assertTrue("Unity's sessions are here too", clinic.open(id).rows.any { it.text("game") == "Beach" })
        clinic.cancel(id, saved, "Test only")
        assertTrue(clinic.send())
        assertEquals("Test only", clinic.open(id).rows.first { it.getString("id") == reading.id }.text("void_reason"))
        leaveOne() // the newest: this one
        assertEquals(401, clinic.web.knee("GET", "/v1/me", "mjar_gone", "x", "x").status)
        clinic.signOut()
        assertEquals(Clinic.State.SignedOut, clinic.state)
    }
}
