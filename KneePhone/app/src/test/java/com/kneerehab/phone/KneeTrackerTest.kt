package com.kneerehab.phone

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test
import kotlin.math.cos
import kotlin.math.sin

/** The same checks as knee_tracker.py's self-test. */
class KneeTrackerTest {
    @Test fun measuresKnownAngles() {
        for (angle in listOf(0.0, 30.0, 45.0, 90.0, 120.0)) {
            assertEquals(angle, kneeBend(body(angle, 10.0), Leg.Left, 90), 0.5)
            assertEquals(angle, kneeBend(body(10.0, angle), Leg.Right, 90), 0.5)
        }
    }

    @Test fun undoesTheCameraAngle() {
        val squeezed = body(20.0, 60.0, squeeze = sin(Math.toRadians(45.0)))
        assertEquals(60.0, kneeBend(squeezed, Leg.Right, 45), 0.5)
    }

    @Test fun followsAMovingLegAndSurvivesASwap() {
        val tracker = KneeTracker()
        for (i in 0 until 300) {
            val right = if (i >= 157) 45.0 else 45 - 45 * cos(i / 30.0 * 1.5)
            val wobble = sin(i * 1.7) * 0.8
            tracker.update(i / 30.0, body(20 + wobble, right + wobble))
        }
        val normal = body(20.0, 45.0)
        val points = normal.points.copyOf()
        for (i in Leg.Left.swapped.indices) for (axis in 0..1) {
            points[2 * Leg.Left.swapped[i] + axis] = normal.points[2 * Leg.Right.swapped[i] + axis]
            points[2 * Leg.Right.swapped[i] + axis] = normal.points[2 * Leg.Left.swapped[i] + axis]
        }
        val result = tracker.update(10.0, Pose(points, normal.scores))!!
        assertEquals(45.0, result.bend.getValue(Leg.Right), 1.5)
        assertEquals(20.0, result.bend.getValue(Leg.Left), 1.5)
    }

    @Test fun aHiddenLegGivesNoAngle() {
        val tracker = KneeTracker()
        val result = tracker.update(0.0, body(20.0, 45.0, hideLeft = true))!!
        assertNull(result.bend[Leg.Left])
        assertEquals(45.0, result.bend.getValue(Leg.Right), 0.5)
        assertNull(tracker.update(0.1, null))
    }
}
