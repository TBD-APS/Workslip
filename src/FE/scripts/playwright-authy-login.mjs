import assert from 'node:assert/strict';
import { mkdir } from 'node:fs/promises';
import path from 'node:path';
import { chromium } from 'playwright';
import { requireLoopbackOrigin } from './playwright-ephemeral-auth.mjs';

// "Log ind med Authy" journeys against the synthetic loopback Authy started by
// tools/boney/authy-login-fixture.mjs. The seeded member is linked to the
// synthetic Entra object id by the runner; Authy decides the Workslip role.
const APP_URL = requireLoopbackOrigin(
  process.env.WORKSLIP_PLAYWRIGHT_APP_URL || 'http://127.0.0.1:5270',
  'WORKSLIP_PLAYWRIGHT_APP_URL',
);
const API_URL = requireLoopbackOrigin(
  process.env.WORKSLIP_PLAYWRIGHT_API_URL || 'http://127.0.0.1:5262',
  'WORKSLIP_PLAYWRIGHT_API_URL',
);
const AUTHY_URL = requireLoopbackOrigin(process.env.WORKSLIP_AUTHY_LOGIN_UX, 'WORKSLIP_AUTHY_LOGIN_UX');
const USER_EMAIL = String(process.env.WORKSLIP_PLAYWRIGHT_USER_EMAIL || 'user@17v3ygzs.mailosaur.net').trim().toLowerCase();
const EVIDENCE_DIR = process.env.WORKSLIP_PLAYWRIGHT_EVIDENCE_DIR?.trim() || '';
const HOME_PATH = '/app/overblik';
const UI_TIMEOUT = 20_000;
// Journey budget: from the login page to the person's home in one click.
const SIGN_IN_CLICK_BUDGET = 1;
const DESKTOP = { width: 1440, height: 1000 };
const PHONE = { width: 375, height: 812 };

// Evidence shows the settled screen, not a frame of an entrance animation.
async function settle(page) {
  await page.evaluate(async () => {
    await document.fonts.ready;
    const finite = document.getAnimations().filter((animation) => {
      const timing = animation.effect?.getComputedTiming?.();
      return timing && Number.isFinite(Number(timing.endTime));
    });
    await Promise.all(finite.map((animation) => animation.finished.catch(() => undefined)));
  });
}

async function screenshot(page, filename) {
  if (!EVIDENCE_DIR) return;
  await settle(page);
  await mkdir(EVIDENCE_DIR, { recursive: true });
  await page.screenshot({ path: path.join(EVIDENCE_DIR, filename), fullPage: true });
}

async function setAuthy(state) {
  const response = await fetch(`${AUTHY_URL}/__state`, {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify(state),
  });
  assert.equal(response.status, 200, 'Synthetic Authy must accept the journey state.');
  return response.json();
}

async function readAuthy() {
  const response = await fetch(`${AUTHY_URL}/__state`);
  assert.equal(response.status, 200, 'Synthetic Authy state must be readable.');
  return response.json();
}

async function assertNoSidewaysScroll(page, label) {
  const widths = await page.evaluate(() => ({
    document: document.documentElement.scrollWidth,
    viewport: window.innerWidth,
  }));
  assert.ok(widths.document <= widths.viewport, `${label}: the page must not scroll sideways.`);
}

async function openLogin(browser, viewport) {
  const context = await browser.newContext({ locale: 'da-DK', timezoneId: 'Europe/Copenhagen', viewport });
  const page = await context.newPage();
  const navigation = await page.goto(`${APP_URL}/login`, { waitUntil: 'domcontentloaded' });
  assert.ok(navigation?.ok(), `/login returned HTTP ${navigation?.status() ?? 'unknown'}.`);
  await page.locator('#login-card').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
  const button = page.locator('#login-authy');
  await button.waitFor({ state: 'visible', timeout: UI_TIMEOUT });
  assert.equal(await button.innerText(), 'Log ind med Authy', 'The Authy action must say what it does.');
  return { context, page, button };
}

async function signedInRole(page) {
  const token = await page.evaluate(() => localStorage.getItem('authToken'));
  assert.ok(token, 'An Authy sign-in must store a normal Workslip session.');
  const response = await fetch(`${API_URL}/api/auth/me`, { headers: { Authorization: `Bearer ${token}` } });
  assert.equal(response.status, 200, 'The Workslip session must be accepted by the API.');
  const me = await response.json();
  assert.equal(String(me.email).toLowerCase(), USER_EMAIL, 'Authy must sign in the linked Workslip person.');
  return me.role;
}

async function signInJourney(browser, { role, expectedRole, evidence }) {
  await setAuthy({ role, active: true });
  const { context, page, button } = await openLogin(browser, DESKTOP);
  try {
    let clicks = 0;
    await button.click();
    clicks += 1;
    await page.waitForURL((url) => url.pathname === HOME_PATH, { timeout: UI_TIMEOUT });
    // The result of the sign-in is on the first screen: the person's own Workslip.
    await page.locator('#app-shell').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    assert.ok(clicks <= SIGN_IN_CLICK_BUDGET, `Authy sign-in took ${clicks} clicks; budget is ${SIGN_IN_CLICK_BUDGET}.`);
    assert.equal(new URL(page.url()).search, '', 'The callback code and state must leave the address bar.');
    assert.equal(await signedInRole(page), expectedRole, `Authy role ${role} must give Workslip role ${expectedRole}.`);
    await screenshot(page, evidence);
  } finally {
    await context.close();
  }
}

async function refusalJourney(browser, { state, message, evidence, viewport = DESKTOP }) {
  await setAuthy(state);
  const { context, page, button } = await openLogin(browser, viewport);
  try {
    await button.click();
    const alert = page.getByRole('alert').filter({ hasText: 'Login med Authy lykkedes ikke' });
    await alert.waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    assert.match(await alert.innerText(), /Login med Authy lykkedes ikke/, 'A refusal must be named plainly.');
    assert.match(await alert.innerText(), message, 'A refusal must say what to do next.');
    assert.equal(await page.evaluate(() => localStorage.getItem('authToken')), null, 'A refusal must not leave a session.');
    await assertNoSidewaysScroll(page, evidence);
    await screenshot(page, evidence);

    const back = page.locator('#authy-callback-back');
    const box = await back.boundingBox();
    assert.ok(box && box.height >= 24 && box.width >= 24, 'The way back must be a real tap target.');
    await back.click();
    await page.waitForURL((url) => url.pathname === '/login', { timeout: UI_TIMEOUT });
    await page.locator('#login-authy').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
  } finally {
    await context.close();
  }
}

async function run() {
  const before = await readAuthy();
  assert.equal(before.failures, 0, 'Synthetic Authy must start clean.');

  const browser = await chromium.launch({ headless: true });
  try {
    // The login page on a phone: the Authy action fits and is easy to tap.
    const phone = await openLogin(browser, PHONE);
    try {
      const box = await phone.button.boundingBox();
      assert.ok(box && box.height >= 24 && box.x >= 0 && box.x + box.width <= PHONE.width,
        'The Authy action must be a whole tap target on a phone.');
      await assertNoSidewaysScroll(phone.page, 'phone login');
      await screenshot(phone.page, 'authy-login-01-phone-login.png');
    } finally {
      await phone.context.close();
    }

    await signInJourney(browser, { role: 'employee', expectedRole: 'User', evidence: 'authy-login-02-employee-home.png' });
    // Authy decides the role on every Authy sign-in.
    await signInJourney(browser, { role: 'admin', expectedRole: 'Admin', evidence: 'authy-login-03-admin-home.png' });
    await refusalJourney(browser, {
      state: { role: 'dispatcher', active: true },
      message: /Din rolle i Authy giver ikke adgang til Workslip/,
      evidence: 'authy-login-04-role-refused.png',
    });
    await refusalJourney(browser, {
      state: { role: 'admin', active: false },
      message: /Din adgang i Authy er ændret/,
      evidence: 'authy-login-05-access-withdrawn-phone.png',
      viewport: PHONE,
    });
  } finally {
    await browser.close();
  }

  const after = await readAuthy();
  assert.equal(after.failures, 0, 'Workslip must only send valid Authy protocol requests.');
  assert.equal(after.exchanges, 4, 'Each Authy journey must exchange exactly one code.');
  assert.ok(after.introspections >= 3, 'Workslip must ask Authy whether access is still active.');
  console.log('[playwright] Authy login journeys passed: employee, admin role sync, refused role, withdrawn access.');
}

run().catch((error) => {
  console.error(error);
  process.exit(1);
});
