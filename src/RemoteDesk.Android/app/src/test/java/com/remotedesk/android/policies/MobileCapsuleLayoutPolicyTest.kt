package com.remotedesk.android.policies

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class MobileCapsuleLayoutPolicyTest {

    @Test
    fun edgeOrientationAndPersistenceRoundTrip() {
        assertTrue(CapsuleEdge.TOP.isHorizontal)
        assertFalse(CapsuleEdge.TOP.isVertical)
        assertTrue(CapsuleEdge.BOTTOM.isHorizontal)
        assertFalse(CapsuleEdge.BOTTOM.isVertical)
        assertTrue(CapsuleEdge.LEFT.isVertical)
        assertFalse(CapsuleEdge.LEFT.isHorizontal)
        assertTrue(CapsuleEdge.RIGHT.isVertical)
        assertFalse(CapsuleEdge.RIGHT.isHorizontal)

        assertEquals(CapsuleEdge.TOP, CapsuleEdge.fromRaw(null))
        assertEquals(CapsuleEdge.TOP, CapsuleEdge.fromRaw("unknown"))
        assertEquals(CapsuleEdge.BOTTOM, CapsuleEdge.fromRaw("  BOTTOM "))
        assertEquals(CapsuleEdge.LEFT, CapsuleEdge.fromRaw("left"))
        assertEquals(CapsuleEdge.RIGHT, CapsuleEdge.fromRaw("Right"))

        val samples = listOf(
            CapsuleDockState(CapsuleEdge.TOP, 0.0f),
            CapsuleDockState(CapsuleEdge.BOTTOM, 0.25f),
            CapsuleDockState(CapsuleEdge.LEFT, 0.5f),
            CapsuleDockState(CapsuleEdge.RIGHT, 0.735f),
            CapsuleDockState(CapsuleEdge.RIGHT, 1.0f),
        )
        for (sample in samples) {
            val serialized = sample.serialize()
            val restored = CapsuleDockState.deserialize(serialized)
            assertEquals(sample.edge, restored.edge)
            assertEquals(sample.alongEdgeFraction, restored.alongEdgeFraction, 0.002f)
        }

        // Fallback & sanitization for invalid persisted payloads
        assertEquals(CapsuleDockState.Default, CapsuleDockState.deserialize(null))
        assertEquals(CapsuleDockState.Default, CapsuleDockState.deserialize("   "))
        assertEquals(CapsuleDockState(CapsuleEdge.RIGHT, 0.35f), CapsuleDockState.deserialize("right:0.35"))
        assertEquals(CapsuleDockState(CapsuleEdge.LEFT, 0.0f), CapsuleDockState.deserialize("left:-200"))
        assertEquals(CapsuleDockState(CapsuleEdge.BOTTOM, 1.0f), CapsuleDockState.deserialize("bottom:2500"))
        assertEquals(CapsuleDockState(CapsuleEdge.TOP, 0.5f), CapsuleDockState.deserialize("bad:notanumber"))

        val fromFields = CapsuleDockState.fromPersistedFields("left", Float.NaN)
        assertEquals(CapsuleDockState(CapsuleEdge.LEFT, 0.5f), fromFields)
        assertEquals(
            CapsuleDockState(CapsuleEdge.RIGHT, 1.0f),
            CapsuleDockState.fromPersistedFields("right", 2.5f),
        )
    }

    @Test
    fun snapToNearestEdgeSelectsClosestEdgeAndPreservesAlongEdgeAnchor() {
        val density = 3f
        val width = 2400f
        val height = 1080f
        val insets = CapsuleSafeInsets(left = 108f, top = 0f, right = 0f, bottom = 48f)

        val topSnap = MobileCapsuleLayoutPolicy.snapToNearestEdge(
            centerX = 1600f,
            centerY = 60f,
            hasRtt = true,
            containerWidth = width,
            containerHeight = height,
            safeInsets = insets,
            density = density,
        )
        assertEquals(CapsuleEdge.TOP, topSnap.edge)
        val topRect = MobileCapsuleLayoutPolicy.computeCollapsedRect(
            dock = topSnap,
            visualState = CapsuleVisualState.ACTIVE,
            hasRtt = true,
            containerWidth = width,
            containerHeight = height,
            safeInsets = insets,
            density = density,
        )
        assertEquals(1600f, topRect.centerX, 1.0f)

        val bottomSnap = MobileCapsuleLayoutPolicy.snapToNearestEdge(
            centerX = 900f,
            centerY = 980f,
            hasRtt = true,
            containerWidth = width,
            containerHeight = height,
            safeInsets = insets,
            density = density,
        )
        assertEquals(CapsuleEdge.BOTTOM, bottomSnap.edge)
        val bottomRect = MobileCapsuleLayoutPolicy.computeCollapsedRect(
            dock = bottomSnap,
            visualState = CapsuleVisualState.ACTIVE,
            hasRtt = true,
            containerWidth = width,
            containerHeight = height,
            safeInsets = insets,
            density = density,
        )
        assertEquals(900f, bottomRect.centerX, 1.0f)

        val leftSnap = MobileCapsuleLayoutPolicy.snapToNearestEdge(
            centerX = 180f,
            centerY = 480f,
            hasRtt = true,
            containerWidth = width,
            containerHeight = height,
            safeInsets = insets,
            density = density,
        )
        assertEquals(CapsuleEdge.LEFT, leftSnap.edge)
        val leftRect = MobileCapsuleLayoutPolicy.computeCollapsedRect(
            dock = leftSnap,
            visualState = CapsuleVisualState.ACTIVE,
            hasRtt = true,
            containerWidth = width,
            containerHeight = height,
            safeInsets = insets,
            density = density,
        )
        assertEquals(480f, leftRect.centerY, 1.0f)

        val rightSnap = MobileCapsuleLayoutPolicy.snapToNearestEdge(
            centerX = 2320f,
            centerY = 620f,
            hasRtt = true,
            containerWidth = width,
            containerHeight = height,
            safeInsets = insets,
            density = density,
        )
        assertEquals(CapsuleEdge.RIGHT, rightSnap.edge)
        val rightRect = MobileCapsuleLayoutPolicy.computeCollapsedRect(
            dock = rightSnap,
            visualState = CapsuleVisualState.ACTIVE,
            hasRtt = true,
            containerWidth = width,
            containerHeight = height,
            safeInsets = insets,
            density = density,
        )
        assertEquals(620f, rightRect.centerY, 1.0f)
    }

    @Test
    fun collapsedActiveAndIdleSizesAdaptOrientationAndHugEdgesTightly() {
        val density = 2f
        val width = 1080f
        val height = 2200f
        val noInsets = CapsuleSafeInsets()
        val activeGap = MobileCapsuleLayoutPolicy.ACTIVE_EDGE_GAP_DP * density

        // Horizontal active vs idle
        val topActiveRtt = MobileCapsuleLayoutPolicy.collapsedSize(CapsuleEdge.TOP, CapsuleVisualState.ACTIVE, hasRtt = true, density = density)
        val topActiveNoRtt = MobileCapsuleLayoutPolicy.collapsedSize(CapsuleEdge.TOP, CapsuleVisualState.ACTIVE, hasRtt = false, density = density)
        val topIdle = MobileCapsuleLayoutPolicy.collapsedSize(CapsuleEdge.TOP, CapsuleVisualState.IDLE, hasRtt = true, density = density)
        assertTrue(topActiveRtt.width > topActiveRtt.height)
        assertTrue(topActiveRtt.width > topActiveNoRtt.width)
        assertTrue(topIdle.width > topIdle.height)
        assertTrue(topIdle.height < topActiveRtt.height)

        // Vertical active vs idle
        val leftActiveRtt = MobileCapsuleLayoutPolicy.collapsedSize(CapsuleEdge.LEFT, CapsuleVisualState.ACTIVE, hasRtt = true, density = density)
        val leftActiveNoRtt = MobileCapsuleLayoutPolicy.collapsedSize(CapsuleEdge.LEFT, CapsuleVisualState.ACTIVE, hasRtt = false, density = density)
        val leftIdle = MobileCapsuleLayoutPolicy.collapsedSize(CapsuleEdge.LEFT, CapsuleVisualState.IDLE, hasRtt = true, density = density)
        assertTrue(leftActiveRtt.height > leftActiveRtt.width)
        assertTrue(leftActiveRtt.height > leftActiveNoRtt.height)
        assertTrue(leftIdle.height > leftIdle.width)
        assertTrue(leftIdle.width < leftActiveRtt.width)

        // True edge-hugging on all 4 edges (IDLE flush at 0, ACTIVE tightly hugged at 4dp)
        val topIdleRect = MobileCapsuleLayoutPolicy.computeCollapsedRect(
            CapsuleDockState(CapsuleEdge.TOP, 0.5f),
            CapsuleVisualState.IDLE,
            true,
            width,
            height,
            noInsets,
            density,
        )
        assertEquals(0f, topIdleRect.y, 0.01f)
        val topActiveRect = MobileCapsuleLayoutPolicy.computeCollapsedRect(
            CapsuleDockState(CapsuleEdge.TOP, 0.5f),
            CapsuleVisualState.ACTIVE,
            true,
            width,
            height,
            noInsets,
            density,
        )
        assertEquals(activeGap, topActiveRect.y, 0.01f)

        val bottomIdleRect = MobileCapsuleLayoutPolicy.computeCollapsedRect(
            CapsuleDockState(CapsuleEdge.BOTTOM, 0.5f),
            CapsuleVisualState.IDLE,
            true,
            width,
            height,
            noInsets,
            density,
        )
        assertEquals(height, bottomIdleRect.bottom, 0.01f)
        val bottomActiveRect = MobileCapsuleLayoutPolicy.computeCollapsedRect(
            CapsuleDockState(CapsuleEdge.BOTTOM, 0.5f),
            CapsuleVisualState.ACTIVE,
            true,
            width,
            height,
            noInsets,
            density,
        )
        assertEquals(height - activeGap, bottomActiveRect.bottom, 0.01f)

        val leftIdleRect = MobileCapsuleLayoutPolicy.computeCollapsedRect(
            CapsuleDockState(CapsuleEdge.LEFT, 0.5f),
            CapsuleVisualState.IDLE,
            true,
            width,
            height,
            noInsets,
            density,
        )
        assertEquals(0f, leftIdleRect.x, 0.01f)
        val leftActiveRect = MobileCapsuleLayoutPolicy.computeCollapsedRect(
            CapsuleDockState(CapsuleEdge.LEFT, 0.5f),
            CapsuleVisualState.ACTIVE,
            true,
            width,
            height,
            noInsets,
            density,
        )
        assertEquals(activeGap, leftActiveRect.x, 0.01f)

        val rightIdleRect = MobileCapsuleLayoutPolicy.computeCollapsedRect(
            CapsuleDockState(CapsuleEdge.RIGHT, 0.5f),
            CapsuleVisualState.IDLE,
            true,
            width,
            height,
            noInsets,
            density,
        )
        assertEquals(width, rightIdleRect.right, 0.01f)
        val rightActiveRect = MobileCapsuleLayoutPolicy.computeCollapsedRect(
            CapsuleDockState(CapsuleEdge.RIGHT, 0.5f),
            CapsuleVisualState.ACTIVE,
            true,
            width,
            height,
            noInsets,
            density,
        )
        assertEquals(width - activeGap, rightActiveRect.right, 0.01f)
    }

    @Test
    fun collapsedRectRespectsDisplayCutoutAndNavigationBarInsets() {
        val density = 3f
        val portraitInsets = CapsuleSafeInsets(left = 0f, top = 120f, right = 0f, bottom = 72f)
        val topIdle = MobileCapsuleLayoutPolicy.computeCollapsedRect(
            dock = CapsuleDockState(CapsuleEdge.TOP, 0.5f),
            visualState = CapsuleVisualState.IDLE,
            hasRtt = true,
            containerWidth = 1080f,
            containerHeight = 2400f,
            safeInsets = portraitInsets,
            density = density,
        )
        assertEquals(120f, topIdle.y, 0.01f)

        val bottomIdle = MobileCapsuleLayoutPolicy.computeCollapsedRect(
            dock = CapsuleDockState(CapsuleEdge.BOTTOM, 0.5f),
            visualState = CapsuleVisualState.IDLE,
            hasRtt = true,
            containerWidth = 1080f,
            containerHeight = 2400f,
            safeInsets = portraitInsets,
            density = density,
        )
        assertEquals(2400f - 72f, bottomIdle.bottom, 0.01f)

        val landscapeInsets = CapsuleSafeInsets(left = 108f, top = 0f, right = 0f, bottom = 0f)
        val leftIdle = MobileCapsuleLayoutPolicy.computeCollapsedRect(
            dock = CapsuleDockState(CapsuleEdge.LEFT, 0.4f),
            visualState = CapsuleVisualState.IDLE,
            hasRtt = true,
            containerWidth = 2400f,
            containerHeight = 1080f,
            safeInsets = landscapeInsets,
            density = density,
        )
        assertEquals(108f, leftIdle.x, 0.01f)

        val topLeftCorner = MobileCapsuleLayoutPolicy.computeCollapsedRect(
            dock = CapsuleDockState(CapsuleEdge.TOP, 0.0f),
            visualState = CapsuleVisualState.ACTIVE,
            hasRtt = true,
            containerWidth = 2400f,
            containerHeight = 1080f,
            safeInsets = landscapeInsets,
            density = density,
        )
        assertTrue(topLeftCorner.x >= 108f + MobileCapsuleLayoutPolicy.ALONG_EDGE_MARGIN_DP * density - 0.01f)
    }

    @Test
    fun touchTargetExpandsSlimIdleHandleWithoutOverflowingBounds() {
        val density = 3f
        val minTouchPx = MobileCapsuleLayoutPolicy.MIN_TOUCH_TARGET_DP * density
        val insets = CapsuleSafeInsets(left = 90f, top = 60f, right = 0f, bottom = 48f)

        for (edge in CapsuleEdge.entries) {
            val visual = MobileCapsuleLayoutPolicy.computeCollapsedRect(
                dock = CapsuleDockState(edge, 0.5f),
                visualState = CapsuleVisualState.IDLE,
                hasRtt = true,
                containerWidth = 2400f,
                containerHeight = 1080f,
                safeInsets = insets,
                density = density,
            )
            val touch = MobileCapsuleLayoutPolicy.computeTouchTargetRect(
                visualRect = visual,
                edge = edge,
                containerWidth = 2400f,
                containerHeight = 1080f,
                safeInsets = insets,
                density = density,
            )
            assertTrue("Touch width >= 32dp for $edge", touch.width >= minTouchPx - 0.01f)
            assertTrue("Touch height >= 32dp for $edge", touch.height >= minTouchPx - 0.01f)
            assertTrue("Touch left within safe bounds for $edge", touch.x >= insets.left - 0.01f)
            assertTrue("Touch right within safe bounds for $edge", touch.right <= 2400f - insets.right + 0.01f)
            assertTrue("Touch top within safe bounds for $edge", touch.y >= insets.top - 0.01f)
            assertTrue("Touch bottom within safe bounds for $edge", touch.bottom <= 1080f - insets.bottom + 0.01f)
        }
    }

    @Test
    fun expandedPanelModesAndClampedAnchorsWorkForAllFourEdges() {
        val density = 2f
        val width = 1600f
        val height = 900f
        val insets = CapsuleSafeInsets(left = 64f, top = 24f, right = 16f, bottom = 40f)
        val margin = MobileCapsuleLayoutPolicy.EXPANDED_PANEL_MARGIN_DP * density

        // TOP -> downward horizontal panel
        val topPlacement = MobileCapsuleLayoutPolicy.computeExpandedPanelPlacement(
            dock = CapsuleDockState(CapsuleEdge.TOP, 0.9f),
            hasRtt = true,
            containerWidth = width,
            containerHeight = height,
            safeInsets = insets,
            panelWidth = 800f,
            panelHeight = 260f,
            density = density,
        )
        assertEquals(ExpandedPanelLayoutMode.HORIZONTAL_TOP, topPlacement.mode)
        assertTrue(topPlacement.mode.isHorizontal)
        assertEquals(insets.top + margin, topPlacement.y, 0.01f)
        assertTrue(topPlacement.x >= insets.left + margin - 0.01f)
        assertTrue(topPlacement.x + 800f <= width - insets.right - margin + 0.01f)

        // BOTTOM -> upward horizontal panel anchored above bottom safe area
        val bottomPlacement = MobileCapsuleLayoutPolicy.computeExpandedPanelPlacement(
            dock = CapsuleDockState(CapsuleEdge.BOTTOM, 0.1f),
            hasRtt = true,
            containerWidth = width,
            containerHeight = height,
            safeInsets = insets,
            panelWidth = 800f,
            panelHeight = 260f,
            density = density,
        )
        assertEquals(ExpandedPanelLayoutMode.HORIZONTAL_BOTTOM, bottomPlacement.mode)
        assertTrue(bottomPlacement.mode.isHorizontal)
        assertEquals(height - insets.bottom - margin - 260f, bottomPlacement.y, 0.01f)
        assertEquals(insets.left + margin, bottomPlacement.x, 0.01f)

        // LEFT -> rightward compact 2-column side drawer near capsule Y, clamped at extremes
        val leftMid = MobileCapsuleLayoutPolicy.computeExpandedPanelPlacement(
            dock = CapsuleDockState(CapsuleEdge.LEFT, 0.5f),
            hasRtt = true,
            containerWidth = width,
            containerHeight = height,
            safeInsets = insets,
            panelWidth = 460f,
            panelHeight = 520f,
            density = density,
        )
        assertEquals(ExpandedPanelLayoutMode.SIDE_DRAWER_LEFT, leftMid.mode)
        assertTrue(leftMid.mode.isSideDrawer)
        assertEquals(insets.left + margin, leftMid.x, 0.01f)
        assertTrue(leftMid.maxWidth <= MobileCapsuleLayoutPolicy.SIDE_DRAWER_MAX_WIDTH_DP * density + 0.01f)

        val leftTopClamp = MobileCapsuleLayoutPolicy.computeExpandedPanelPlacement(
            dock = CapsuleDockState(CapsuleEdge.LEFT, 0.0f),
            hasRtt = true,
            containerWidth = width,
            containerHeight = height,
            safeInsets = insets,
            panelWidth = 460f,
            panelHeight = 520f,
            density = density,
        )
        assertEquals(insets.top + margin, leftTopClamp.y, 0.01f)

        val leftBottomClamp = MobileCapsuleLayoutPolicy.computeExpandedPanelPlacement(
            dock = CapsuleDockState(CapsuleEdge.LEFT, 1.0f),
            hasRtt = true,
            containerWidth = width,
            containerHeight = height,
            safeInsets = insets,
            panelWidth = 460f,
            panelHeight = 520f,
            density = density,
        )
        assertEquals(height - insets.bottom - margin - 520f, leftBottomClamp.y, 0.01f)

        // RIGHT -> leftward compact 2-column side drawer anchored to right safe area
        val rightMid = MobileCapsuleLayoutPolicy.computeExpandedPanelPlacement(
            dock = CapsuleDockState(CapsuleEdge.RIGHT, 0.5f),
            hasRtt = true,
            containerWidth = width,
            containerHeight = height,
            safeInsets = insets,
            panelWidth = 460f,
            panelHeight = 520f,
            density = density,
        )
        assertEquals(ExpandedPanelLayoutMode.SIDE_DRAWER_RIGHT, rightMid.mode)
        assertTrue(rightMid.mode.isSideDrawer)
        assertEquals(width - insets.right - margin - 460f, rightMid.x, 0.01f)
        assertTrue(rightMid.y >= insets.top + margin - 0.01f)
        assertTrue(rightMid.y + 520f <= height - insets.bottom - margin + 0.01f)
    }

    @Test
    fun extremeInputsAndTinyViewportsStayFiniteAndInBounds() {
        val tinyInsets = CapsuleSafeInsets(left = 80f, top = 60f, right = 80f, bottom = 60f)

        val drag = MobileCapsuleLayoutPolicy.clampDragRect(
            rawX = Float.NaN,
            rawY = Float.POSITIVE_INFINITY,
            width = 200f,
            height = 200f,
            containerWidth = 120f,
            containerHeight = 100f,
            safeInsets = tinyInsets,
        )
        assertTrue(drag.x.isFinite() && drag.y.isFinite())
        assertTrue(drag.width >= 1f && drag.height >= 1f)

        val snap = MobileCapsuleLayoutPolicy.snapToNearestEdge(
            centerX = Float.NaN,
            centerY = Float.NEGATIVE_INFINITY,
            hasRtt = false,
            containerWidth = 120f,
            containerHeight = 100f,
            safeInsets = tinyInsets,
            density = 0f,
        )
        assertTrue(snap.alongEdgeFraction in 0f..1f)

        val placement = MobileCapsuleLayoutPolicy.computeExpandedPanelPlacement(
            dock = CapsuleDockState(CapsuleEdge.RIGHT, 0.8f),
            hasRtt = false,
            containerWidth = 120f,
            containerHeight = 100f,
            safeInsets = tinyInsets,
            panelWidth = 500f,
            panelHeight = 500f,
            density = 2f,
        )
        assertTrue(placement.x.isFinite() && placement.y.isFinite())
        assertTrue(placement.maxWidth >= 1f && placement.maxHeight >= 1f)
        assertEquals(3_000L, MobileCapsuleLayoutPolicy.IDLE_TIMEOUT_MS)
    }
}
