package com.kneerehab.phone

import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.time.Instant
import java.util.UUID
import kotlin.math.abs
import kotlin.math.roundToInt

/** What the patient trains. Only that is a result: a knee resting at 50 degrees did not fail to straighten. */
enum class Movement { Bend, Straighten, Both }

/** One finished measurement. There is no field for a picture or a name. */
class Reading(
    val leg: Leg, val movement: Movement, val cameraAngle: Int, val startedAt: Instant, val seconds: Double,
    val bestBend: Double?, val straightest: Double?, val seenPercent: Int, val overLimit: Boolean, val tracker: String,
    val samples: List<Pair<Int, Double?>>, val id: String = UUID.randomUUID().toString(),
) {
    var pain: Int? = null

    fun toJson(): JSONObject = JSONObject()
        .put("id", id).put("started_at", stamp(startedAt)).put("ended_at", stamp(startedAt.plusMillis((seconds * 1000).toLong())))
        .put("leg", leg.name).put("movement", movement.name).put("origin", "Camera").put("camera_angle", cameraAngle).put("duration_s", tenth(seconds))
        .put("best_bend", tenth(bestBend)).put("straightest", tenth(straightest)).put("seen_percent", seenPercent)
        .put("pain", pain ?: JSONObject.NULL).put("over_limit", overLimit).put("tracker", tracker)
        .put("samples", JSONArray(samples.map { JSONArray(listOf(it.first, tenth(it.second))) }))

    private fun tenth(value: Double?): Any = if (value == null) JSONObject.NULL else (value * 10).roundToInt() / 10.0
}

/**
 * Best bend and straightest knee, by the same rules as Unity's AngleMeasure: a value counts when the knee stayed there
 * for [HOLD]; impossible jumps and moments without the leg start the count again.
 */
class AngleMeasure {
    private val window = ArrayDeque<Pair<Double, Double>>() // time, angle
    var bend: Double? = null
        private set
    var straight: Double? = null
        private set
    private var before: Double? = null
    private var now: Double? = null

    fun add(seconds: Double, angle: Double) {
        before = now
        now = angle
        window.lastOrNull()?.let { (time, before) -> if (seconds - time > GAP || abs(angle - before) > JUMP) window.clear() }
        window += seconds to angle
        if (seconds - window.first().first < HOLD - 0.0001) return
        while (window.size > 2 && seconds - window[1].first >= HOLD - 0.0001) window.removeFirst()
        val low = window.minOf { it.second }
        val high = window.maxOf { it.second }
        bend = maxOf(bend ?: low, low)
        straight = minOf(straight ?: high, high)
    }

    fun lost() {
        window.clear()
        before = null
        now = null
    }

    /** The knee is past [limit] now, and not only in one wrong picture. Also on a phone too slow to measure anything. */
    fun past(limit: Double) = (before ?: 0.0) > limit && (now ?: 0.0) > limit

    private companion object {
        const val HOLD = 0.2
        const val JUMP = 40.0
        const val GAP = 0.25
    }
}

/** Collects one measurement while it runs. The camera thread adds to it and the screen reads it. */
class Recording(val leg: Leg, val movement: Movement, private val cameraAngle: Int, private val limit: Double?, private val tracker: String, private val start: Double) {
    private val startedAt = Instant.now()
    private val samples = mutableListOf<Pair<Int, Double?>>()
    private val measure = AngleMeasure()
    private var frames = 0
    private var seen = 0
    private var last = start
    private var lastSample = Double.NEGATIVE_INFINITY
    private var everOver = false

    @get:Synchronized val bestBend get() = measure.bend.takeIf { movement != Movement.Straighten }
    @get:Synchronized val straightest get() = measure.straight.takeIf { movement != Movement.Bend }

    /** The knee is past the safety limit right now. */
    @get:Synchronized var over = false
        private set

    @Synchronized
    fun add(seconds: Double, bend: Double?) {
        frames++
        last = seconds
        if (bend == null) measure.lost() else { seen++; measure.add(seconds, bend) }
        over = bend != null && limit != null && measure.past(limit)
        everOver = everOver || over
        if (seconds - lastSample >= SAMPLE_SECONDS) {
            lastSample = seconds
            samples += ((seconds - start) * 1000).roundToInt() to bend // null = a gap in the curve
        }
    }

    fun tooLong(seconds: Double) = seconds - start >= MAX_SECONDS

    fun seconds(now: Double) = now - start

    /** Null when nothing was measured: there is nothing to save then. */
    @Synchronized
    fun finish(): Reading? {
        if (bestBend == null && straightest == null) return null
        return Reading(leg, movement, cameraAngle, startedAt, last - start, bestBend, straightest, 100 * seen / frames, everOver, tracker, samples.toList())
    }

    private companion object {
        const val SAMPLE_SECONDS = 0.099 // about 10 a second is plenty for a graph
        const val MAX_SECONDS = 600.0
    }
}

/** Readings of the first version, for codes typed by hand. Nobody knows whose they are, so they are only shown. */
fun oldReadings(files: File): List<JSONObject> = File(files, "readings").listFiles().orEmpty()
    .filter { it.extension in listOf("waiting", "sent", "refused") }.sortedByDescending { it.name }
    .mapNotNull { try { JSONObject(it.readText()) } catch (_: Exception) { null } }
