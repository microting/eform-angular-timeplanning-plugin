import { test, expect } from '@playwright/test';
import { LoginPage } from '../../../Page objects/Login.page';
import { PluginPage } from '../../../Page objects/Plugin.page';

// All INTECT endpoints are mocked: the spec checks the UI contract, not a live INTECT tenant.
test.describe('Payroll INTECT', () => {
  test.describe.configure({ timeout: 180000 });

  const options = [
    { userEmploymentId: 11, fullName: 'Anna Example' },
    { userEmploymentId: 12, fullName: 'Bo Example' },
    { userEmploymentId: 13, fullName: 'Bo Example' },
  ];

  test('should configure INTECT, match employees and push a period', async ({ page }) => {
    const json = (body: unknown) => ({ status: 200, contentType: 'application/json', body: JSON.stringify(body) });

    await page.route('**/api/time-planning-pn/payroll/settings', async route => {
      if (route.request().method() === 'GET') {
        await route.fulfill(json({
          success: true,
          model: {
            payrollSystem: 3, cutoffDay: 19, apiBaseUrl: 'https://api.testintect.app/',
            apiKey: 'user@example.com', hasApiSecret: true, externalCompanyId: 1,
          },
        }));
      } else {
        await route.fulfill(json({ success: true }));
      }
    });
    await page.route('**/api/time-planning-pn/payroll/intect/test-connection', route =>
      route.fulfill(json({ success: true, message: 'Connection OK' })));
    await page.route('**/api/time-planning-pn/payroll/intect/employee-matches', async route => {
      if (route.request().method() === 'GET') {
        await route.fulfill(json({
          success: true,
          model: [
            { sdkSiteId: 1, workerName: 'Anna Example', currentUserEmploymentId: null, suggestedUserEmploymentId: 11, ambiguous: false, options },
            { sdkSiteId: 2, workerName: 'Bo Example', currentUserEmploymentId: null, suggestedUserEmploymentId: null, ambiguous: true, options },
          ],
        }));
      } else {
        await route.fulfill(json({ success: true }));
      }
    });
    await page.route('**/api/time-planning-pn/payroll/push', route =>
      route.fulfill(json({
        success: true,
        model: {
          sent: 1, updated: 0, deleted: 0, unchanged: 1, skipped: 1, failed: 0,
          lines: [
            { sdkSiteId: 1, workerName: 'Anna Example', date: '2026-04-01T00:00:00', payCode: 'NORMAL', hours: 7.5, outcome: 'Sent', reason: null },
            { sdkSiteId: 1, workerName: 'Anna Example', date: '2026-04-02T00:00:00', payCode: 'NORMAL', hours: 7.5, outcome: 'Unchanged', reason: null },
            { sdkSiteId: 2, workerName: 'Bo Example', date: '2026-04-01T00:00:00', payCode: 'SICK', hours: 7.4, outcome: 'Skipped', reason: 'No INTECT employment matched' },
          ],
        },
      })));

    await page.goto('http://localhost:4200');
    await new LoginPage(page).login();

    // ---- Settings: INTECT fields ----
    const settingsGetPromise = page.waitForResponse(
      r => r.url().includes('/api/time-planning-pn/settings') && r.request().method() === 'GET'
    );
    await new PluginPage(page).Navbar.goToPluginsPage();
    await page.locator('[id^="actionMenu"]').scrollIntoViewIfNeeded();
    await page.locator('[id^="actionMenu"]').click({ force: true });
    await page.locator('#plugin-settings-link0').click();
    await settingsGetPromise;
    await page.waitForTimeout(2000);

    await expect(page.locator('#intectEnvironmentSelect')).toBeVisible();
    await expect(page.locator('#intectUsername')).toHaveValue('user@example.com');
    // The stored password is never echoed back: the field is blank and only the placeholder hints.
    await expect(page.locator('#intectPassword')).toHaveValue('');
    await expect(page.locator('#intectCompanyId')).toHaveValue('1');

    // ---- Test connection ----
    await page.locator('#testIntectConnection').click();
    await expect(page.locator('#toast-container')).toContainText('Connection OK');

    // Test connection uses the stored settings, so it is disabled while an edit is unsaved.
    await page.locator('#intectUsername').fill('other@example.com');
    await expect(page.locator('#testIntectConnection')).toBeDisabled();
    await page.locator('#intectUsername').fill('user@example.com');
    await expect(page.locator('#testIntectConnection')).toBeEnabled();

    // ---- Match dialog: ambiguous is not pre-confirmed ----
    await page.locator('#matchIntectEmployees').click();
    await page.locator('mat-dialog-container').waitFor({ state: 'visible', timeout: 10000 });
    const rows = page.locator('.intect-match-row');
    await expect(rows).toHaveCount(2);
    await expect(rows.nth(1).locator('.intect-ambiguous-badge')).toBeVisible();
    await expect(rows.nth(1).locator('mat-checkbox input')).not.toBeChecked();
    await expect(page.locator('#saveIntectMatchBtn')).toBeDisabled();

    // Confirm the unique suggestion, then save: only that row is sent
    await rows.nth(0).locator('mat-checkbox input').check();
    const [putReq] = await Promise.all([
      page.waitForRequest(r => r.url().includes('/payroll/intect/employee-matches') && r.method() === 'PUT'),
      page.locator('#saveIntectMatchBtn').click(),
    ]);
    expect(putReq.postDataJSON()).toEqual([{ sdkSiteId: 1, userEmploymentId: 11 }]);
    await expect(page.locator('mat-dialog-container')).toHaveCount(0, { timeout: 5000 });

    // ---- Dashboard: push ----
    await page.locator('mat-nested-tree-node').filter({ hasText: 'Timeregistrering' }).click();
    await page.locator('mat-tree-node').filter({ hasText: 'Dashboard' }).click();
    await page.waitForTimeout(3000);

    await page.locator('#payroll-export').click();
    await page.locator('mat-dialog-container').waitFor({ state: 'visible', timeout: 10000 });
    await expect(page.locator('#confirmPayrollExportBtn')).toContainText(/Send to INTECT|Send til INTECT/);

    await page.locator('#confirmPayrollExportBtn').click();
    await expect(page.locator('#intectPushSummary')).toBeVisible();
    // Unchanged lines are hidden from the table
    await expect(page.locator('.intect-push-line')).toHaveCount(2);
    await expect(page.locator('#intectPushLines')).toContainText('No INTECT employment matched');
    await page.locator('#cancelPayrollExportBtn').click();
    await expect(page.locator('mat-dialog-container')).toHaveCount(0, { timeout: 5000 });
  });
});
