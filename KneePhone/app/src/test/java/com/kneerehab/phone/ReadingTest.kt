package com.kneerehab.phone

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class ReadingTest {
    private fun measure(vararg angles: Double?, step: Double = 1 / 30.0) = AngleMeasure().apply {
        angles.forEachIndexed { i, angle -> if (angle == null) lost() else add(i * step, angle) }
    }

    @Test fun aValueCountsWhenTheKneeStaysThere() {
        val held = measure(*(List(10) { 20.0 } + List(8) { 60.0 }).toTypedArray())
        assertEquals(60.0, held.bend!!, 0.0) // 0.23 s
        assertEquals(20.0, held.straight!!, 0.0)
        val short = measure(*(List(10) { 20.0 } + List(5) { 50.0 } + List(10) { 20.0 }).toTypedArray())
        assertEquals(20.0, short.bend!!, 0.0)
    }

    @Test fun impossibleJumpsAndGapsStartAgain() {
        assertEquals(20.0, measure(*(List(10) { 20.0 } + List(5) { 170.0 } + List(10) { 20.0 }).toTypedArray()).bend!!, 0.0)
        assertNull(measure(50.0, 50.0, 50.0, null, 50.0, 50.0, 50.0, null, 50.0, 50.0).bend)
        assertNull(measure(50.0, 50.0, 50.0, step = 0.3).bend)
    }

    @Test fun onlyWhatWasTrainedIsAResult() {
        val bend = reading(movement = Movement.Bend).toJson()
        assertTrue(bend.isNull("straightest"))
        assertTrue(bend.getDouble("best_bend") > 60)
        val straighten = reading(movement = Movement.Straighten).toJson()
        assertTrue(straighten.isNull("best_bend"))
        assertFalse(straighten.isNull("straightest"))
        val both = reading()
        assertEquals(98, both.seenPercent)
        assertTrue(both.samples.any { it.second == null }) // the gaps stay gaps
        assertTrue(both.samples.size in 90..101)
        assertTrue(Regex("\\d{4}-\\d\\d-\\d\\dT\\d\\d:\\d\\d:\\d\\d\\.\\d{3}Z").matches(both.toJson().getString("started_at")))
        assertTrue(both.toJson().isNull("pain"))
    }

    @Test fun datesAlwaysHaveMilliseconds() = assertEquals("2026-12-26T10:00:00.000Z", stamp(java.time.Instant.parse("2026-12-26T10:00:00Z")))

    @Test fun theLimit() {
        val recording = Recording(Leg.Right, Movement.Bend, 90, 90.0, "test", 0.0)
        for (i in 0..9) recording.add(i / 30.0, 80.0)
        recording.add(10 / 30.0, 95.0)
        assertFalse(recording.over) // one picture may be wrong
        recording.add(11 / 30.0, 96.0)
        assertTrue(recording.over)
        recording.add(12 / 30.0, 80.0)
        assertFalse(recording.over)
        assertTrue(recording.finish()!!.overLimit)
    }

    @Test fun aSlowPhoneStillWarns() {
        val recording = Recording(Leg.Right, Movement.Bend, 90, 90.0, "test", 0.0)
        for (i in 0..5) recording.add(i * 0.5, 95.0)
        assertTrue(recording.over)
        recording.add(3.0, null)
        assertFalse(recording.over)
        recording.add(3.5, 95.0)
        assertFalse(recording.over)
    }

    @Test fun aKneeNeverSeenGivesNothing() {
        val recording = Recording(Leg.Left, Movement.Both, 90, 90.0, "test", 0.0)
        recording.add(1.0, null)
        assertNull(recording.finish())
    }
}
