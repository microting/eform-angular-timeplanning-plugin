import { expect, Page } from '@playwright/test';

const BASE_URL = 'http://localhost:4200';

/**
 * Waits until the host has restarted after plugin activation and serves the
 * Time Planning plugin's API.
 *
 * Confirming #pluginOKBtn makes the host call Program.Restart(), reload its
 * plugins and run the plugin's EF migrations on load. The
 * /api/time-planning-pn/settings route only exists once that has finished, so
 * a JSON success from it (with a freshly issued admin token) is the readiness
 * signal.
 * Each attempt fetches a new token because the restart may reject or drop
 * requests made against the previous host instance.
 *
 * Fails the test if the plugin is not ready within `timeout` ms.
 */
export async function waitForTimePlanningPluginReady(page: Page, timeout = 170000): Promise<void> {
  await expect(async () => {
    const tokenRes = await page.request.post(`${BASE_URL}/api/auth/token`, {
      form: { username: 'admin@admin.com', password: 'secretpassword', grant_type: 'password' },
      timeout: 10000,
    });
    expect(tokenRes.status()).toBe(200);
    const accessToken = (await tokenRes.json()).model.accessToken;
    expect(accessToken).toBeTruthy();

    const settingsRes = await page.request.get(`${BASE_URL}/api/time-planning-pn/settings`, {
      headers: { Authorization: `Bearer ${accessToken}` },
      timeout: 10000,
    });
    // Before the restart the route does not exist, and the host's SPA
    // fallback (UseAngularMiddleware) answers that 404 with a 200 index.html,
    // so the status alone cannot tell old host from new: require the
    // plugin's own JSON OperationDataResult.
    expect(settingsRes.status()).toBe(200);
    expect(settingsRes.headers()['content-type'] ?? '').toContain('application/json');
    expect((await settingsRes.json()).success).toBe(true);
  }).toPass({ timeout, intervals: [2000] });
}
