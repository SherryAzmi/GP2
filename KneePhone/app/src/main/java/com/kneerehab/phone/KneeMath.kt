package com.kneerehab.phone

import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.acos
import kotlin.math.hypot
import kotlin.math.sin

/** The 26 body points the model gives, in pixels of the picture, each with a 0..1 score. */
class Pose(val points: FloatArray, val scores: FloatArray) {
    fun x(i: Int) = points[2 * i]
    fun y(i: Int) = points[2 * i + 1]

    companion object {
        const val COUNT = 26
        const val MIN_SCORE = 0.3f
    }
}

enum class Leg(val hip: Int, val knee: Int, val ankle: Int, val toe: Int, val swapped: IntArray) {
    Left(11, 13, 15, 20, intArrayOf(13, 15, 20, 22, 24)),
    Right(12, 14, 16, 21, intArrayOf(14, 16, 21, 23, 25));

    fun score(pose: Pose) = minOf(pose.scores[hip], pose.scores[knee], pose.scores[ankle])
}

/**
 * Knee bend in degrees, 0 = straight. [cameraAngle] is where the camera stands from the patient's front (90 = side):
 * from other angles the leg looks squeezed sideways, so it is stretched back first.
 */
fun kneeBend(pose: Pose, leg: Leg, cameraAngle: Int): Double {
    val stretch = 1.0 / sin(cameraAngle * PI / 180.0)
    val ax = (pose.x(leg.hip) - pose.x(leg.knee)) * stretch
    val ay = (pose.y(leg.hip) - pose.y(leg.knee)).toDouble()
    val cx = (pose.x(leg.ankle) - pose.x(leg.knee)) * stretch
    val cy = (pose.y(leg.ankle) - pose.y(leg.knee)).toDouble()
    val size = hypot(ax, ay) * hypot(cx, cy)
    if (size == 0.0) return 0.0
    return 180.0 - acos(((ax * cx + ay * cy) / size).coerceIn(-1.0, 1.0)) * 180.0 / PI
}

/** In a side view the model can swap left and right from frame to frame: follow each leg by where it was. */
fun keepLegsApart(pose: Pose, previous: Pose?): Pose {
    if (previous == null) return pose
    fun distance(now: IntArray, before: IntArray): Double {
        var sum = 0.0
        for (i in now.indices) {
            val dx = pose.x(now[i]) - previous.x(before[i])
            val dy = pose.y(now[i]) - previous.y(before[i])
            sum += (dx * dx + dy * dy).toDouble()
        }
        return kotlin.math.sqrt(sum)
    }
    val left = Leg.Left.swapped
    val right = Leg.Right.swapped
    val same = distance(left, left) + distance(right, right)
    val swapped = distance(left, right) + distance(right, left)
    if (swapped >= same * 0.7) return pose
    val points = pose.points.copyOf()
    val scores = pose.scores.copyOf()
    for (i in left.indices) {
        val l = left[i]
        val r = right[i]
        for (axis in 0..1) {
            points[2 * l + axis] = pose.points[2 * r + axis]
            points[2 * r + axis] = pose.points[2 * l + axis]
        }
        scores[l] = pose.scores[r]
        scores[r] = pose.scores[l]
    }
    return Pose(points, scores)
}

/** Smooths hard when the value is still and hardly at all when it moves fast. Same tuning as KneeTracker. */
class OneEuroFilter {
    private var value: Double? = null
    private var speed = 0.0

    private fun alpha(cutoff: Double, dt: Double): Double {
        val r = 2.0 * PI * cutoff * dt
        return r / (r + 1.0)
    }

    fun next(new: Double, dt: Double): Double {
        val old = value ?: return new.also { value = it }
        speed += alpha(1.0, dt) * ((new - old) / dt - speed)
        return (old + alpha(1.5 + 0.05 * abs(speed), dt) * (new - old)).also { value = it }
    }
}

/** Follows both legs and gives the smoothed bend of each, or null for a leg the camera can't use right now. */
class KneeTracker {
    private var previous: Pose? = null
    private val filters = Leg.entries.associateWith { OneEuroFilter() }.toMutableMap()
    private val lastSeen = mutableMapOf<Leg, Double>()
    var cameraAngle = 90
        set(value) {
            if (field != value) lastSeen.clear() // old values can't be compared with new ones
            field = value
        }

    class Result(val pose: Pose, val bend: Map<Leg, Double>)

    fun update(seconds: Double, found: Pose?): Result? {
        if (found == null) {
            previous = null
            return null
        }
        val pose = keepLegsApart(found, previous)
        previous = pose
        val bend = mutableMapOf<Leg, Double>()
        for (leg in Leg.entries) {
            if (leg.score(pose) < Pose.MIN_SCORE) continue
            val last = lastSeen[leg]
            if (last == null || seconds - last > LOST_SECONDS) filters[leg] = OneEuroFilter()
            val dt = if (last == null) 1.0 / 30.0 else maxOf(seconds - last, 1e-3)
            lastSeen[leg] = seconds
            bend[leg] = filters.getValue(leg).next(kneeBend(pose, leg, cameraAngle), dt)
        }
        return Result(pose, bend)
    }

    private companion object {
        const val LOST_SECONDS = 0.5
    }
}
