package com.kneerehab.phone

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import kotlin.random.Random

@RunWith(RobolectricTestRunner::class)
class PrivacyTest {
    // Noise everywhere: a pixel that comes out unchanged was let through.
    private val noise = Random(1).let { random ->
        Frame(1280, 720, IntArray(1280 * 720) { random.nextInt() or (255 shl 24) })
    }

    private fun sharp(out: Frame, x: Int, y: Int): Boolean {
        var same = 0
        for (dy in -4..4) for (dx in -4..4) {
            val at = (y + dy) * out.width + x + dx
            if (out.pixels[at] == noise.pixels[at]) same++
        }
        return same > 40
    }

    /** KneeTracker's figure with a head seen from the side: nose, eyes, ears, top, neck. */
    private fun patient() = body(20.0, 45.0).also { pose ->
        listOf(0 to (670 to 90), 1 to (662 to 80), 2 to (662 to 80), 3 to (635 to 85), 4 to (635 to 85), 17 to (640 to 45),
            18 to (640 to 145)).forEach { (i, at) ->
            pose.points[2 * i] = at.first.toFloat()
            pose.points[2 * i + 1] = at.second.toFloat()
        }
    }

    private fun faceHidden(out: Frame) = listOf(670 to 90, 662 to 80, 635 to 85, 640 to 45).none { sharp(out, it.first, it.second) }

    @Test fun hidesOnlyTheFace() {
        val out = Privacy().hide(noise, patient(), 0.0)
        assertTrue(faceHidden(out))
        for ((x, y) in listOf(100 to 400, 1200 to 100, 640 to 300, 675 to 490)) assertTrue("$x, $y", sharp(out, x, y))
        val hidden = out.pixels.indices.count { out.pixels[it] != noise.pixels[it] }
        assertTrue("$hidden", hidden < out.pixels.size / 20)
    }

    @Test fun anUnsureFaceIsStillHidden() {
        val pose = patient()
        for (i in intArrayOf(0, 1, 2, 3, 4, 17)) pose.scores[i] = 0.2f
        val out = Privacy().hide(noise, pose, 0.0)
        assertTrue(faceHidden(out))
        assertTrue(sharp(out, 675, 490))
    }

    @Test fun losingThePatientForAMomentKeepsTheFaceHidden() {
        val privacy = Privacy()
        assertEquals(noise, privacy.hide(noise, null, 0.0)) // nobody yet: a clear picture
        privacy.hide(noise, patient(), 1.0)
        assertTrue(faceHidden(privacy.hide(noise, null, 2.0)))
        assertEquals(noise, privacy.hide(noise, null, 4.0))
    }

    @Test fun hidesARealFace() = PoseModel(model("find.onnx"), model("pose_fast.onnx")).use { model ->
        val frame = person()
        val pose = model.look(frame)!!
        val out = Privacy().hide(frame, pose, 0.0)
        keep(out.toBitmap(), "face_hidden")
        // The face in person.png: forehead to chin, ear to ear.
        var kept = 0
        for (y in 90..320) for (x in 175..350) if (out.pixels[y * out.width + x] == frame.pixels[y * out.width + x]) kept++
        assertEquals(0.0, kept / (230.0 * 175), 0.03)
    }
}
