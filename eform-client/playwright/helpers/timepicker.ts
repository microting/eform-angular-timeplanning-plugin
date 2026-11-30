import { expect, Page } from '@playwright/test';

/**
 * Shared driver for the ngx-material-timepicker (13.1.1) clock-face dialog,
 * used by every 24-hour picker in the plugin.
 *
 * Library behaviour this relies on (fesm2015/ngx-material-timepicker.js):
 * - The overlay `ngx-material-timepicker-container` is appended to <body> on
 *   open and destroyed on close (DomService.appendTimepickerToBody /
 *   destroyTimepicker). Ok -> setTime() -> close() runs a 0.2s leave
 *   animation first and destroys the container when it is done.
 * - The hours and minutes faces sit in an [ngSwitch] on activeTimeUnit, so
 *   picking an hour REMOVES `ngx-material-timepicker-24-hours-face` and
 *   creates `ngx-material-timepicker-minutes-face`; both are never present
 *   at once. Both render the same `.clock-face` element, so a click aimed at
 *   the minute face that lands before the switch sets the wrong hour.
 * - A face ignores clicks while its faceTime list is empty, so each face is
 *   only clicked once its numbers have rendered.
 *
 * The clock face is 290x290px with its center at (145, 145): the outer ring
 * (radius 100) holds hours 1-12 and the minutes, the inner ring (radius 60)
 * holds 0 and 13-23. The +1 y nudge at 3 and 9 o'clock keeps the click off the
 * horizontal center line: the library's countAngleByCords treats y === y0 as
 * the first quarter, so an un-nudged 9 o'clock click would register as 3.
 */
const CX = 145;
const CY = 145;

function facePosition(angleDeg: number, radius: number): { x: number; y: number } {
  const rad = angleDeg * Math.PI / 180;
  return {
    x: Math.round(CX + radius * Math.sin(rad)),
    y: Math.round(CY - radius * Math.cos(rad)) + (Math.abs(Math.cos(rad)) < 0.01 ? 1 : 0),
  };
}

/**
 * Picks 'HH:MM' in an already-open timepicker and waits until it has closed.
 * Fails (does not swallow) if a face never appears or the overlay never closes.
 */
export async function pickTime(page: Page, timeStr: string): Promise<void> {
  const [hourStr, minuteStr] = timeStr.split(':');
  const h = parseInt(hourStr, 10);
  const m = parseInt(minuteStr, 10);

  const hoursFace = page.locator('ngx-material-timepicker-24-hours-face');
  await expect(hoursFace.locator('.clock-face__number').first()).toBeVisible({ timeout: 5000 });
  await hoursFace.locator('.clock-face').click({
    position: facePosition((h % 12) * 30, (h === 0 || h > 12) ? 60 : 100),
  });

  const minutesFace = page.locator('ngx-material-timepicker-minutes-face');
  await expect(minutesFace.locator('.clock-face__number').first()).toBeVisible({ timeout: 5000 });
  await minutesFace.locator('.clock-face').click({ position: facePosition(m * 6, 100) });

  await page.locator('.timepicker-button span').filter({ hasText: 'Ok' }).click();
  await expect(page.locator('ngx-material-timepicker-container')).toHaveCount(0, { timeout: 10000 });
}

/** Opens the picker bound to `[data-testid="<testId>"]` and picks 'HH:MM'. */
export async function setTimepickerValue(page: Page, testId: string, timeStr: string): Promise<void> {
  await page.locator(`[data-testid="${testId}"]`).click();
  await pickTime(page, timeStr);
}
