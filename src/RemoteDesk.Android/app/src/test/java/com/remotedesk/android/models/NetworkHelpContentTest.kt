package com.remotedesk.android.models

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test

class NetworkHelpContentTest {
    @Test
    fun guideUrlAndDeployCommandAreValid() {
        assertEquals(
            "https://github.com/zhengbaiyang/remote-desk/blob/main/docs/aliyun-server-guide.md",
            NetworkHelpContent.FULL_ALIYUN_GUIDE_URL,
        )
        assertTrue(NetworkHelpContent.DEPLOY_COMMAND.contains("git clone https://github.com/zhengbaiyang/remote-desk.git"))
        assertTrue(NetworkHelpContent.DEPLOY_COMMAND.contains("bash server/deploy.sh"))
    }

    @Test
    fun tutorialContainsAllFourStepsAndRequiredPortsAndAntiArrearsGuidance() {
        val steps = NetworkHelpContent.tutorialSteps
        assertEquals(4, steps.size)
        assertEquals(listOf(1, 2, 3, 4), steps.map { it.number })
        steps.forEach { step ->
            assertTrue("Step ${step.number} title should not be blank", step.title.isNotBlank())
            assertTrue("Step ${step.number} summary should not be blank", step.summary.isNotBlank())
            assertTrue("Step ${step.number} highlights should not be empty", step.highlights.isNotEmpty())
        }

        val combinedTutorialText = buildString {
            appendLine(NetworkHelpContent.TUTORIAL_INTRO)
            for (rule in NetworkHelpContent.requiredPorts) {
                appendLine("${rule.port} ${rule.protocol} ${rule.purpose}")
            }
            for (step in steps) {
                appendLine(step.title)
                appendLine(step.summary)
                step.highlights.forEach { appendLine(it) }
                step.command?.let { appendLine(it) }
            }
        }

        assertTrue(combinedTutorialText.contains("2C2G"))
        assertTrue(combinedTutorialText.contains("300"))
        assertTrue(combinedTutorialText.contains("20"))
        assertTrue(combinedTutorialText.contains("50"))
        assertTrue(combinedTutorialText.contains("11020"))
        assertTrue(combinedTutorialText.contains("11010"))
        assertTrue(combinedTutorialText.contains("11011"))
        assertTrue(combinedTutorialText.contains("server/deploy.sh"))
        assertTrue(combinedTutorialText.contains("Docker"))
        assertTrue(combinedTutorialText.contains("邀请码"))

        val deployStep = steps.firstOrNull { it.command != null }
        assertNotNull(deployStep)
        assertTrue(deployStep!!.command!!.contains("server/deploy.sh"))
    }

    @Test
    fun bothAiAgentPromptScenariosArePresentCompleteAndDistinct() {
        val scenarios = NetworkHelpContent.promptScenarios
        assertEquals(2, scenarios.size)

        val existingServer = scenarios.first { it.id == NetworkHelpContent.EXISTING_SERVER_SCENARIO_ID }
        val zeroToHero = scenarios.first { it.id == NetworkHelpContent.ZERO_TO_HERO_SCENARIO_ID }

        assertEquals("已有服务器 · 一键托管部署", existingServer.title)
        assertEquals("从零开始 · 阿里云 300 元券带教", zeroToHero.title)
        assertFalse(existingServer.prompt == zeroToHero.prompt)

        for (scenario in scenarios) {
            assertTrue(scenario.title.isNotBlank())
            assertTrue(scenario.compactLabel.isNotBlank())
            assertTrue(scenario.subtitle.isNotBlank())
            assertTrue(scenario.prompt.isNotBlank())
            assertTrue(scenario.prompt.contains("11020"))
            assertTrue(scenario.prompt.contains("11010"))
            assertTrue(scenario.prompt.contains("11011"))
            assertTrue(scenario.prompt.contains("Docker"))
            assertTrue(scenario.prompt.contains("server/deploy.sh"))
            assertTrue(scenario.prompt.contains("/api/v1/health"))
        }

        // Scenario 1 specific requirements
        assertTrue(existingServer.prompt.contains("SSH"))
        assertTrue(existingServer.prompt.contains("ufw"))
        assertTrue(existingServer.prompt.contains("firewalld"))
        assertTrue(existingServer.prompt.contains("server/.env"))
        assertTrue(existingServer.prompt.contains("server/data/sync/"))

        // Scenario 2 specific requirements
        assertTrue(zeroToHero.prompt.contains("1~2"))
        assertTrue(zeroToHero.prompt.contains("300"))
        assertTrue(zeroToHero.prompt.contains("2C2G"))
        assertTrue(zeroToHero.prompt.contains("50~100"))
        assertTrue(zeroToHero.prompt.contains("1~3"))
        assertTrue(zeroToHero.prompt.contains("自动续费"))
        assertTrue(zeroToHero.prompt.contains("Workbench"))
        assertTrue(zeroToHero.prompt.contains("¥20~¥50"))
        assertTrue(zeroToHero.prompt.contains("余额预警"))
        assertTrue(zeroToHero.prompt.contains("预算"))
    }
}
