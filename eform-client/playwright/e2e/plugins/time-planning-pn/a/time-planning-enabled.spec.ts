import { test, expect } from '@playwright/test';
import { LoginPage } from '../../../Page objects/Login.page';
import { PluginPage } from '../../../Page objects/Plugin.page';
import { waitForTimePlanningPluginReady } from '../../../../helpers/plugin-ready';

test.describe('Enable Time Planning plugin', () => {
  test.describe.configure({ timeout: 240000 });

  test.beforeEach(async ({ page }) => {
    await page.goto('http://localhost:4200');
    await new LoginPage(page).login();
    await new PluginPage(page).Navbar.goToPluginsPage();
  });

  test('should enable Time registration plugin', async ({ page }) => {
    const pluginName = 'Microting Time Planning Plugin';

    await page.locator('.mat-mdc-row').filter({ hasText: pluginName }).first()
      .locator('[id^="actionMenu"]').click();
    await page.waitForTimeout(500);

    await page.locator('#plugin-status-button0').scrollIntoViewIfNeeded();
    await page.locator('#plugin-status-button0').waitFor({ state: 'visible' });
    await page.locator('#plugin-status-button0').click();
    await page.waitForTimeout(500);

    if (await page.locator('#pluginOKBtn').count() > 0) {
      await page.locator('#pluginOKBtn').click();
      // Host restarts and migrates the plugin; wait until its API answers.
      await waitForTimePlanningPluginReady(page);
    }

    await page.goto('http://localhost:4200');
    await new LoginPage(page).login();
    await new PluginPage(page).Navbar.goToPluginsPage();

    await page.locator('.mat-mdc-row').filter({ hasText: pluginName }).first()
      .locator('[id^="actionMenu"]').click();
    await page.waitForTimeout(500);

    await expect(
      page.locator('#plugin-status-button0').locator('mat-icon')
    ).toContainText('toggle_on');
  });
});
