package com.kneerehab.phone

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import kotlin.math.abs

/** person.json is what the PC tracker's library (rtmlib) finds in person.png. The phone must find the same. */
@RunWith(RobolectricTestRunner::class)
class PoseModelTest {
    private val expected = JSONObject(String(resource("person.json")))

    @Test fun fineModelMatchesPc() = compare("pose_fine.onnx", "m")

    @Test fun fastModelMatchesPc() = compare("pose_fast.onnx", "s")

    private fun compare(file: String, name: String) = PoseModel(model("find.onnx"), model(file)).use { model ->
        val frame = person()
        val box = model.findPerson(frame)!!
        val pcBox = expected.getJSONArray("boxes").getJSONArray(0)
        for (i in 0..3) assertEquals(pcBox.getDouble(i), box[i].toDouble(), 3.0)

        val pose = model.findPoints(frame, box)
        val pc = expected.getJSONObject(name)
        var checked = 0
        for (i in 0 until Pose.COUNT) {
            val score = pc.getJSONArray("scores").getDouble(i)
            assertEquals("score $i", score, pose.scores[i].toDouble(), 0.1)
            if (score < 0.5) continue // the points it is unsure of can land anywhere
            val point = pc.getJSONArray("points").getJSONArray(i)
            val off = maxOf(abs(point.getDouble(0) - pose.x(i)), abs(point.getDouble(1) - pose.y(i)))
            assert(off < 6) { "point $i is $off pixels off" }
            checked++
        }
        assert(checked >= 9) { checked }
    }

    @Test fun emptyPictureHasNobody() = PoseModel(model("find.onnx"), model("pose_fast.onnx")).use {
        assertNull(it.look(Frame(480, 640, IntArray(480 * 640) { 0xFF707070.toInt() })))
    }
}
