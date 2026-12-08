package com.minirp.app

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.Text
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.navigation.NavHostController
import androidx.navigation.compose.rememberNavController
import androidx.navigation.toRoute
import androidx.navigationevent.DirectNavigationEventInput
import androidx.navigationevent.NavigationEvent
import com.minirp.app.ui.PageNavHost
import com.minirp.app.ui.PopupBackState
import com.minirp.app.ui.SurfaceBackHandler
import com.minirp.app.ui.page
import com.minirp.app.ui.popPage
import com.minirp.app.ui.pushPage
import com.minirp.app.ui.rememberPopupBackState
import com.minirp.app.ui.rememberSurfaceDismissal
import kotlinx.serialization.Serializable
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class NavigationSafetyTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    @Serializable
    private data class Destination(val name: String)

    @Test
    fun popupConsumesBackImmediatelyBeforeItsWindowHasFocus() {
        lateinit var menu: PopupBackState
        var parentBacks = 0
        val input = DirectNavigationEventInput()
        compose.setContent {
            SurfaceBackHandler(enabled = true) { parentBacks++ }
            menu = rememberPopupBackState()
        }
        compose.runOnIdle {
            compose.activity.navigationEventDispatcher.addInput(input)
            menu.expanded = true
            input.backCompleted()
            assertFalse(menu.expanded)
            assertEquals(0, parentBacks)
            input.backCompleted()
            assertEquals(1, parentBacks)
            compose.activity.navigationEventDispatcher.removeInput(input)
        }
    }

    @Test
    fun sameDestinationWithDifferentArgumentsKeepsHistoryAndIgnoresStaleClicks() {
        lateinit var navigation: NavHostController
        compose.setContent {
            navigation = rememberNavController()
            PageNavHost(navigation, Destination("Root")) {
                page<Destination> { Text(it.toRoute<Destination>().name) }
            }
        }
        compose.runOnIdle {
            val root = checkNotNull(navigation.currentBackStackEntry)
            assertFalse(navigation.pushPage(Destination("Root"), from = root))
            assertTrue(navigation.pushPage(Destination("First details"), from = root))
            assertFalse(navigation.pushPage(Destination("Stale selection"), from = root))
            val first = checkNotNull(navigation.currentBackStackEntry)
            assertFalse(navigation.pushPage(Destination("First details"), from = first))
            assertTrue(navigation.pushPage(Destination("Second details"), from = first))
            assertFalse(navigation.popPage(first))
        }
        compose.onNodeWithText("Second details").assertIsDisplayed()
        compose.runOnIdle { assertTrue(navigation.popPage(checkNotNull(navigation.currentBackStackEntry))) }
        compose.onNodeWithText("First details").assertIsDisplayed()
    }

    @Test
    fun rapidBackWhileSurfaceClosesDoesNotReachThePageBelow() {
        val shown = mutableStateOf(true)
        var dismissed = 0
        var pageBacks = 0
        val input = DirectNavigationEventInput()
        compose.activity.runOnUiThread { compose.activity.navigationEventDispatcher.addInput(input) }
        compose.setContent {
            SurfaceBackHandler(enabled = true) { pageBacks++ }
            if (shown.value) {
                val motion = rememberSurfaceDismissal()
                LaunchedEffect(motion) { motion.show() }
                motion.HandleBack(enabled = true) {
                    dismissed++
                    shown.value = false
                }
                Box(Modifier.fillMaxSize().testTag("overlay"))
            }
        }
        compose.onNodeWithTag("overlay").assertIsDisplayed()
        compose.mainClock.autoAdvance = false
        try {
            compose.runOnIdle {
                val start = NavigationEvent(swipeEdge = NavigationEvent.EDGE_LEFT)
                input.backStarted(start)
                input.backProgressed(NavigationEvent(progress = .7f, swipeEdge = NavigationEvent.EDGE_LEFT))
                input.backCancelled()
                input.backStarted(start)
                input.backCompleted()
                input.backCompleted()
                assertEquals(0, pageBacks)
            }
        } finally {
            compose.mainClock.autoAdvance = true
        }
        compose.onNodeWithTag("overlay").assertDoesNotExist()
        compose.runOnIdle {
            assertEquals(1, dismissed)
            assertEquals(0, pageBacks)
            input.backCompleted()
            assertEquals(1, pageBacks)
            compose.activity.navigationEventDispatcher.removeInput(input)
        }
    }

    @Test
    fun pushingAfterPredictiveCommitClearsTheOldPageTransform() {
        lateinit var navigation: NavHostController
        val input = DirectNavigationEventInput()
        compose.setContent {
            navigation = rememberNavController()
            PageNavHost(navigation, Destination("Root")) {
                page<Destination> { Text(it.toRoute<Destination>().name) }
            }
        }
        compose.runOnIdle {
            compose.activity.navigationEventDispatcher.addInput(input)
            navigation.pushPage(Destination("First details"))
        }
        val root = compose.onNodeWithText("Root")
        compose.onNodeWithText("First details").assertIsDisplayed()
        compose.runOnIdle {
            input.backStarted(NavigationEvent(swipeEdge = NavigationEvent.EDGE_LEFT))
            input.backProgressed(NavigationEvent(progress = .6f, swipeEdge = NavigationEvent.EDGE_LEFT))
        }
        root.assertIsDisplayed()
        compose.mainClock.autoAdvance = false
        try {
            compose.runOnIdle { input.backCompleted() }
            compose.mainClock.advanceTimeUntil(200) { navigation.currentBackStackEntry?.toRoute<Destination>()?.name == "Root" }
            compose.runOnIdle { assertTrue(navigation.pushPage(Destination("New details"))) }
        } finally {
            compose.mainClock.autoAdvance = true
        }
        compose.onNodeWithText("New details").assertIsDisplayed()
        compose.runOnIdle {
            assertTrue(navigation.popPage(checkNotNull(navigation.currentBackStackEntry)))
            compose.activity.navigationEventDispatcher.removeInput(input)
        }
        root.assertIsDisplayed()
        assertEquals(0f, root.fetchSemanticsNode().boundsInRoot.left, 1f)
    }
}
