package com.remotedesk.android.policies

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.math.abs

class MobileViewportTransformTest {

    @Test
    fun roundTripViewAndStreamCoordinatesAcrossOrientationsAndZoom() {
        val cases = listOf(
            // Portrait phone viewing 16:9 stream
            Quad(1080, 2400, 1920, 1080),
            // Landscape phone viewing 16:9 stream
            Quad(2400, 1080, 1920, 1080),
            // Tablet viewing 16:9 stream
            Quad(2560, 1600, 1920, 1080),
            // Landscape phone viewing 16:10 stream
            Quad(2400, 1080, 2560, 1600),
        )

        val transforms = listOf(
            ViewportTransformState(1.0f, 0f, 0f),
            ViewportTransformState(2.25f, 180f, -95f),
            ViewportTransformState(3.5f, -320f, 140f),
        )

        for (c in cases) {
            for (rawTransform in transforms) {
                val transform = MobileViewportTransform.clampPan(
                    state = rawTransform,
                    hostWidth = c.hostW,
                    hostHeight = c.hostH,
                    streamWidth = c.streamW,
                    streamHeight = c.streamH,
                )

                val samplePoints = listOf(
                    0f to 0f,
                    (c.streamW - 1) * 0.5f to (c.streamH - 1) * 0.5f,
                    (c.streamW - 1) * 0.25f to (c.streamH - 1) * 0.75f,
                    (c.streamW - 1).toFloat() to (c.streamH - 1).toFloat(),
                )

                for ((sx, sy) in samplePoints) {
                    val viewPt = MobileViewportTransform.mapStreamToView(
                        streamX = sx,
                        streamY = sy,
                        transform = transform,
                        hostWidth = c.hostW,
                        hostHeight = c.hostH,
                        streamWidth = c.streamW,
                        streamHeight = c.streamH,
                    )
                    val (mappedX, mappedY) = MobileViewportTransform.mapViewToStream(
                        viewX = viewPt.x,
                        viewY = viewPt.y,
                        transform = transform,
                        hostWidth = c.hostW,
                        hostHeight = c.hostH,
                        streamWidth = c.streamW,
                        streamHeight = c.streamH,
                    )
                    assertTrue(
                        "Expected X within 1px (got $mappedX vs $sx) for $c @ $transform",
                        abs(mappedX.toInt() - sx) <= 1.0f,
                    )
                    assertTrue(
                        "Expected Y within 1px (got $mappedY vs $sy) for $c @ $transform",
                        abs(mappedY.toInt() - sy) <= 1.0f,
                    )
                }
            }
        }
    }

    @Test
    fun pinchAndPanMaintainsExactOneToOneAnchorWithoutDrift() {
        val hostW = 1920
        val hostH = 1080
        val streamW = 1920
        val streamH = 1080

        val initial = ViewportTransformState(zoomScale = 2.0f, panOffsetX = 40f, panOffsetY = -30f)
        val prevFocusX = 640f
        val prevFocusY = 420f
        val currFocusX = 740f
        val currFocusY = 390f

        val (streamBeforeX, streamBeforeY) = MobileViewportTransform.mapViewToStream(
            viewX = prevFocusX,
            viewY = prevFocusY,
            transform = initial,
            hostWidth = hostW,
            hostHeight = hostH,
            streamWidth = streamW,
            streamHeight = streamH,
        )

        val afterZoomPan = MobileViewportTransform.applyPinchAndPan(
            current = initial,
            prevFocusX = prevFocusX,
            prevFocusY = prevFocusY,
            currFocusX = currFocusX,
            currFocusY = currFocusY,
            scaleFactor = 1.25f,
            hostWidth = hostW,
            hostHeight = hostH,
            streamWidth = streamW,
            streamHeight = streamH,
        )

        val (streamAfterX, streamAfterY) = MobileViewportTransform.mapViewToStream(
            viewX = currFocusX,
            viewY = currFocusY,
            transform = afterZoomPan,
            hostWidth = hostW,
            hostHeight = hostH,
            streamWidth = streamW,
            streamHeight = streamH,
        )

        assertTrue(abs(streamAfterX.toInt() - streamBeforeX.toInt()) <= 1)
        assertTrue(abs(streamAfterY.toInt() - streamBeforeY.toInt()) <= 1)

        // Pure pan (scaleFactor = 1.0) shifts pan offset by exact 1:1 finger travel.
        val afterPurePan = MobileViewportTransform.applyPinchAndPan(
            current = initial,
            prevFocusX = 500f,
            prevFocusY = 500f,
            currFocusX = 620f,
            currFocusY = 450f,
            scaleFactor = 1.0f,
            hostWidth = hostW,
            hostHeight = hostH,
            streamWidth = streamW,
            streamHeight = streamH,
        )
        assertEquals(initial.panOffsetX + 120f, afterPurePan.panOffsetX, 0.01f)
        assertEquals(initial.panOffsetY - 50f, afterPurePan.panOffsetY, 0.01f)
    }

    @Test
    fun clampPanRespectsLetterboxedVideoBoundsAndSnapsNearOne() {
        // Portrait 1080x2400 viewing 1920x1080 -> drawRect is 1080x608.
        // At zoom=2.0: scaledDrawW=2160 (maxPanX=540), scaledDrawH=1216 < 2400 (maxPanY=0).
        val clamped = MobileViewportTransform.clampPan(
            state = ViewportTransformState(zoomScale = 2.0f, panOffsetX = 900f, panOffsetY = 500f),
            hostWidth = 1080,
            hostHeight = 2400,
            streamWidth = 1920,
            streamHeight = 1080,
        )
        assertEquals(540f, clamped.panOffsetX, 0.5f)
        assertEquals(0f, clamped.panOffsetY, 0.01f)

        // Zoom <= 1.01 snaps cleanly back to (1.0, 0, 0).
        val snapped = MobileViewportTransform.clampPan(
            state = ViewportTransformState(zoomScale = 1.008f, panOffsetX = 50f, panOffsetY = -40f),
            hostWidth = 1080,
            hostHeight = 2400,
            streamWidth = 1920,
            streamHeight = 1080,
        )
        assertEquals(ViewportTransformState(1.0f, 0f, 0f), snapped)
    }

    private data class Quad(val hostW: Int, val hostH: Int, val streamW: Int, val streamH: Int)
}
