import assert from 'node:assert/strict';
import process from 'node:process';
import { mkdir } from 'node:fs/promises';
import path from 'node:path';
import { requireLoopbackOrigin, seedLocalBrowserSession } from './playwright-ephemeral-auth.mjs';

const APP_URL = requireLoopbackOrigin(
  process.env.WORKSLIP_PLAYWRIGHT_APP_URL || 'http://127.0.0.1:5270',
  'WORKSLIP_PLAYWRIGHT_APP_URL',
);
const API_URL = requireLoopbackOrigin(
  process.env.WORKSLIP_PLAYWRIGHT_API_URL || 'http://127.0.0.1:5262',
  'WORKSLIP_PLAYWRIGHT_API_URL',
);
const ADMIN_EMAIL = String(process.env.WORKSLIP_PLAYWRIGHT_ADMIN_EMAIL || 'admin@17v3ygzs.mailosaur.net').trim();
const USER_EMAIL = String(process.env.WORKSLIP_PLAYWRIGHT_USER_EMAIL || 'user@17v3ygzs.mailosaur.net').trim();
const UI_TIMEOUT = 25_000;

const { chromium, devices } = await import('playwright');
const browser = await chromium.launch({ headless: true });

async function assertNoBrowserErrors(page, label) {
  const pageErrors = [];
  const consoleErrors = [];
  page.on('pageerror', (error) => pageErrors.push(error.message));
  page.on('console', (message) => {
    if (message.type() === 'error') consoleErrors.push(message.text());
  });
  return () => {
    assert.deepEqual(pageErrors, [], `${label} page errors: ${pageErrors.join(' | ')}`);
    assert.deepEqual(consoleErrors, [], `${label} console errors: ${consoleErrors.join(' | ')}`);
  };
}

async function exerciseAdmin(contextOptions, label) {
  const context = await browser.newContext({
    ...contextOptions,
    locale: 'da-DK',
    timezoneId: 'Europe/Copenhagen',
  });
  await seedLocalBrowserSession(context, {
    appUrl: APP_URL,
    apiUrl: API_URL,
    email: ADMIN_EMAIL,
  });

  const page = await context.newPage();
  const verifyErrors = await assertNoBrowserErrors(page, label);

  const analyticsResponse = page.waitForResponse((response) => {
    const url = new URL(response.url());
    return response.request().method() === 'GET'
      && url.pathname === '/api/worksheets/all/report/power-bi/data';
  }, { timeout: UI_TIMEOUT });

  const navigation = await page.goto(`${APP_URL}/app/lederanalyse`, {
    waitUntil: 'domcontentloaded',
    timeout: UI_TIMEOUT,
  });
  assert.ok(navigation?.ok(), `${label} Lederanalyse returned HTTP ${navigation?.status() ?? 'unknown'}.`);
  assert.equal((await analyticsResponse).status(), 200, `${label} analytics endpoint must return 200 for Admin.`);

  await page.locator('#leader-analysis-page').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
  await page.locator('#leader-analysis-powerbi').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
  await page.locator('#admin-power-bi-job-status').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
  await page.locator('#overview-power-bi-heading').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
  await page.locator('#leader-analysis-kpi-active').waitFor({ state: 'visible', timeout: UI_TIMEOUT });

  const yearAnalytics = page.locator('#overview-year-analytics');
  await yearAnalytics.waitFor({ state: 'visible', timeout: UI_TIMEOUT });
  const yearSelect = page.locator('#overview-year-select');
  await yearSelect.waitFor({ state: 'visible', timeout: UI_TIMEOUT });
  assert.equal(await yearSelect.inputValue(), String(new Date().getFullYear()), `${label} yearly analytics must default to the current year.`);
  await page.locator('#overview-year-chart').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
  await page.locator('#overview-year-table').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
  assert.match(await yearAnalytics.textContent() ?? '', /Sager i året/i, `${label} yearly analytics must show the year total.`);
  assert.match(await yearAnalytics.textContent() ?? '', /Afviste pr\. godkendt/i, `${label} yearly analytics must show rejection frequency.`);

  if (label === 'admin-mobile') {
    const viewport = page.viewportSize();
    assert.ok(viewport && viewport.width <= 430, `${label} must run at a phone-sized viewport.`);
    const yearBodyWidth = await page.evaluate(() => document.documentElement.scrollWidth);
    assert.ok(yearBodyWidth <= viewport.width + 2, `${label} yearly analytics must not introduce horizontal page overflow.`);
  }

  await page.locator('#overview-analytics-tab-employees').click();
  const employeePanel = page.locator('#overview-analytics-panel-employees');
  await employeePanel.waitFor({ state: 'visible', timeout: UI_TIMEOUT });
  assert.match(await employeePanel.textContent() ?? '', /fakturerbar værdi/i, `${label} employee analytics must explain billable value.`);

  await page.locator('#overview-analytics-tab-customers').click();
  await page.locator('#overview-analytics-panel-customers').waitFor({ state: 'visible', timeout: UI_TIMEOUT });

  if (label === 'admin-mobile') {
    const viewport = page.viewportSize();
    assert.ok(viewport && viewport.width <= 430, `${label} must run at a phone-sized viewport.`);
    const bodyWidth = await page.evaluate(() => document.documentElement.scrollWidth);
    assert.ok(bodyWidth <= viewport.width + 2, `${label} must not introduce horizontal page overflow.`);
  }

  const reportConfigResponsePromise = page.waitForResponse((response) => {
    const url = new URL(response.url());
    return response.request().method() === 'GET'
      && url.pathname === '/api/worksheets/all/report/power-bi';
  }, { timeout: UI_TIMEOUT });

  const timerNavigation = await page.goto(`${APP_URL}/app/timer`, {
    waitUntil: 'domcontentloaded',
    timeout: UI_TIMEOUT,
  });
  assert.ok(timerNavigation?.ok(), `${label} Timer returned HTTP ${timerNavigation?.status() ?? 'unknown'}.`);

  const reportConfigResponse = await reportConfigResponsePromise;
  assert.equal(reportConfigResponse.status(), 200, `${label} Power BI report config must return 200 for Admin.`);
  const reportConfig = await reportConfigResponse.json();

  if (reportConfig?.url) {
    await page.locator('#timer-power-bi-report').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await page.locator('#power-bi-report-title').waitFor({ state: 'visible', timeout: UI_TIMEOUT });

    const embeddedFrame = page.locator('#timer-power-bi-frame');
    if (reportConfig.embedUrl) {
      await embeddedFrame.waitFor({ state: 'visible', timeout: UI_TIMEOUT });
      const src = await embeddedFrame.getAttribute('src');
      assert.match(src ?? '', /^https:\/\/app\.powerbi\.com\/reportEmbed\?/i, `${label} Timer must use the secure Power BI embed endpoint.`);
    } else {
      assert.equal(await embeddedFrame.count(), 0, `${label} Timer must not render an iframe without a secure embed URL.`);
      assert.match(
        await page.locator('#timer-power-bi-report').textContent() ?? '',
        /Rapporten kan ikke indlejres sikkert/i,
        `${label} Timer must explain why a configured report cannot be embedded.`,
      );
    }
  } else {
    await page.locator('#timer-page').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    assert.equal(await page.locator('#timer-power-bi-report').count(), 0, `${label} must hide unconfigured Power BI from the product UI.`);
    assert.equal(await page.locator('#timer-power-bi-frame').count(), 0, `${label} must not render an unconfigured Power BI iframe.`);
  }

  if (label === 'admin-mobile') {
    const viewport = page.viewportSize();
    const bodyWidth = await page.evaluate(() => document.documentElement.scrollWidth);
    assert.ok(viewport && bodyWidth <= viewport.width + 2, `${label} Timer Power BI surface must not introduce horizontal overflow.`);
  }

  verifyErrors();
  await context.close();
}

async function exerciseNormalUser() {
  const context = await browser.newContext({
    viewport: { width: 1280, height: 800 },
    locale: 'da-DK',
    timezoneId: 'Europe/Copenhagen',
  });
  await seedLocalBrowserSession(context, {
    appUrl: APP_URL,
    apiUrl: API_URL,
    email: USER_EMAIL,
  });

  const page = await context.newPage();
  const verifyErrors = await assertNoBrowserErrors(page, 'normal-user');
  let analyticsRequests = 0;
  page.on('request', (request) => {
    const url = new URL(request.url());
    if (url.pathname === '/api/worksheets/all/report/power-bi/data') {
      analyticsRequests += 1;
    }
  });

  const navigation = await page.goto(`${APP_URL}/app/overblik`, {
    waitUntil: 'domcontentloaded',
    timeout: UI_TIMEOUT,
  });
  assert.ok(navigation?.ok(), `Normal-user Overview returned HTTP ${navigation?.status() ?? 'unknown'}.`);
  await page.locator('#recent-jobs-heading').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
  assert.equal(await page.locator('#admin-power-bi-job-status').count(), 0, 'Normal user must not render the Admin analytics dashboard.');
  assert.equal(await page.locator('#favorite-customers-heading').count(), 0, 'Normal user must not render Admin favorite customers.');
  assert.equal(await page.locator('#recent-documents-heading').count(), 0, 'Normal user must not render Admin latest documents.');
  assert.equal(analyticsRequests, 0, 'Normal user must not request the Admin analytics endpoint.');

  verifyErrors();
  await context.close();
}

async function exerciseCustomerChoice(contextOptions, label) {
  const fixture = requireLoopbackOrigin(process.env.WORKSLIP_CUSTOMER_METADATA_UX, 'WORKSLIP_CUSTOMER_METADATA_UX');
  const setState = async (state) => {
    const response = await fetch(`${fixture}/__state`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(state) });
    assert.equal(response.status, 200, 'Owned synthetic metadata state must update.');
  };
  const context = await browser.newContext({ ...contextOptions, locale: 'da-DK', timezoneId: 'Europe/Copenhagen' });
  const session = await seedLocalBrowserSession(context, { appUrl: APP_URL, apiUrl: API_URL, email: ADMIN_EMAIL });
  const page = await context.newPage();
  const errors = []; page.on('pageerror', error => errors.push(error.message));
  const evidence = path.join(process.env.WORKSLIP_PLAYWRIGHT_EVIDENCE_DIR || path.join(process.cwd(), 'artifacts'), 'customer-features');
  await mkdir(evidence, { recursive: true });
  try {
    await setState({ enabled: true, unavailable: false, foreignScope: false });
    // A direct Timer visit must not depend on Lederanalyse's lazy-loaded CSS.
    await page.goto(`${APP_URL}/app/timer`, { waitUntil: 'domcontentloaded', timeout: UI_TIMEOUT });
    await page.waitForFunction(() => document.getElementById('power-bi-module-status')?.dataset.state === 'enabled', undefined, { timeout: UI_TIMEOUT });
    await page.locator('#power-bi-module-status').scrollIntoViewIfNeeded();
    await page.screenshot({ path: path.join(evidence, `${label}-first-timer.png`), fullPage: true });
    await page.goto(`${APP_URL}/app/lederanalyse`, { waitUntil: 'domcontentloaded', timeout: UI_TIMEOUT });
    await page.locator('#leader-analysis-powerbi').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await page.locator('#leader-analysis-kpi-active').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    const core = await page.locator('#leader-analysis-kpi-active').textContent();
    assert.equal(await page.locator('#power-bi-module-status').getAttribute('data-state'), 'enabled');
    assert.equal(await page.locator('#power-bi-manage-modules').getAttribute('href'),
      'https://authy.mrsoftware.dk/apps/a5400000-0000-4000-8000-000000000001/organizations/a5400000-0000-4000-8000-000000000004/features');
    await setState({ enabled: false });
    await page.locator('#power-bi-check-modules').click();
    await page.waitForFunction(() => document.getElementById('power-bi-module-status')?.dataset.state === 'disabled', undefined, { timeout: UI_TIMEOUT });
    assert.equal(await page.locator('#leader-analysis-powerbi').count(), 0);
    assert.equal(await page.locator('#leader-analysis-bemanding').count(), 0);
    assert.equal(await page.locator('#leader-analysis-sagsokonomi').count(), 0);
    assert.equal(await page.locator('#leader-analysis-kpi-active').textContent(), core);
    const denied = await context.request.get(`${API_URL}/api/worksheets/all/report/power-bi/data?historyMonths=1`,
      { headers: { Authorization: `Bearer ${session.token}` } });
    assert.equal(denied.status(), 403); assert.equal((await denied.json()).error, 'customer_feature_disabled');
    await page.screenshot({ path: path.join(evidence, `${label}-paused.png`), fullPage: true });

    await page.goto(`${APP_URL}/app/timer`, { waitUntil: 'domcontentloaded', timeout: UI_TIMEOUT });
    await page.waitForFunction(() => document.getElementById('power-bi-module-status')?.dataset.state === 'disabled', undefined, { timeout: UI_TIMEOUT });
    assert.equal(await page.locator('#timer-power-bi-report').count(), 0);
    const csvButton = page.locator('#hours-export-csv-button');
    const hasDesktopCsv = page.viewportSize().width > 760;
    assert.equal(await csvButton.count(), 1, 'The native CSV action remains mounted while the customer report is paused.');
    assert.equal(await csvButton.isVisible(), hasDesktopCsv, 'Preserve the existing desktop CSV / phone PDF layout.');
    if (hasDesktopCsv) {
      const downloading = page.waitForEvent('download', { timeout: UI_TIMEOUT });
      await csvButton.click();
      const csv = await downloading;
      assert.ok(csv.suggestedFilename().endsWith('.csv'), 'Paused customer reporting must retain the real native CSV download.');
      assert.equal(await csv.failure(), null);
    }
    await page.locator('#hours-export-preview-button').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await setState({ enabled: true });
    const configured = page.waitForResponse(response => new URL(response.url()).pathname === '/api/worksheets/all/report/power-bi', { timeout: UI_TIMEOUT });
    await page.locator('#power-bi-check-modules').click();
    assert.equal((await configured).status(), 200);
    await setState({ unavailable: true });
    const unavailable = page.waitForResponse(response => new URL(response.url()).pathname === '/api/customer-features' && response.status() === 503, { timeout: UI_TIMEOUT });
    await page.locator('#power-bi-check-modules').click();
    await unavailable;
    await page.waitForFunction(() => document.getElementById('power-bi-module-status')?.dataset.state === 'unavailable', undefined, { timeout: UI_TIMEOUT });
    assert.equal(await page.locator('#timer-power-bi-frame').count(), 0);
    assert.equal(await page.locator('#timer-power-bi-open').count(), 0);
    assert.equal(await csvButton.isVisible(), hasDesktopCsv);
    const previewing = page.waitForResponse(response => response.request().method() === 'GET'
      && new URL(response.url()).pathname === '/api/worksheets/all/report/pdf/preview', { timeout: UI_TIMEOUT });
    await page.locator('#hours-export-preview-button').click();
    assert.equal((await previewing).status(), 200, 'The actual native PDF preview must remain available during a metadata outage.');
    await page.locator('#hours-pdf-preview-page-0').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await page.locator('#hours-pdf-preview-close').click();
    await page.locator('#hours-pdf-preview-dialog').waitFor({ state: 'hidden', timeout: UI_TIMEOUT });
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth) <= page.viewportSize().width + 2,
      'Native export and unavailable module controls must fit the viewport.');
    await page.screenshot({ path: path.join(evidence, `${label}-unavailable.png`), fullPage: true });
    await setState({ unavailable: false, enabled: true });
    await page.locator('#power-bi-check-modules').click();
    await page.waitForFunction(() => document.getElementById('power-bi-module-status')?.dataset.state === 'enabled', undefined, { timeout: UI_TIMEOUT });
    await page.goto(`${APP_URL}/app/lederanalyse`, { waitUntil: 'domcontentloaded', timeout: UI_TIMEOUT });
    await page.locator('#leader-analysis-powerbi').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    const width = page.viewportSize().width;
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth) <= width + 2, 'Module controls must fit the viewport.');
    await page.screenshot({ path: path.join(evidence, `${label}-enabled.png`), fullPage: true });
    assert.deepEqual(errors, []);
  } finally {
    await setState({ enabled: true, unavailable: false, foreignScope: false });
    await context.close();
  }
}

try {
  await exerciseAdmin({ viewport: { width: 1280, height: 800 } }, 'admin-desktop');
  await exerciseAdmin(devices['iPhone 13'], 'admin-mobile');
  await exerciseNormalUser();
  await exerciseCustomerChoice({ viewport: { width: 1280, height: 800 } }, 'modules-desktop');
  await exerciseCustomerChoice(devices['iPhone 13'], 'modules-phone');
  console.log('[playwright] Live Admin Lederanalyse + Timer Power BI integration passed on desktop/mobile.');
} finally {
  await browser.close();
}
