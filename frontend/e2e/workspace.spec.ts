import { test, expect } from '@playwright/test'
test('sign-in, registration and recovery are usable without a live account', async ({ page }) => {
  await page.route('**/api/v1/auth/csrf', route => route.fulfill({ json: { token: 'test-csrf' } }))
  await page.route('**/api/v1/auth/refresh', route => route.fulfill({ status: 401, json: { code: 'invalid_session' } }))
  await page.goto('/')
  await expect(page.getByRole('heading', { name: 'Welcome back' })).toBeVisible()
  await page.getByRole('button', { name: 'Create an account' }).click()
  await expect(page.getByLabel('Full name')).toBeVisible()
  await expect(page.getByLabel('Password')).toHaveAttribute('minlength', '12')
  await page.getByRole('button', { name: 'Sign in', exact: true }).click()
  await page.getByRole('button', { name: 'Forgot password?' }).click()
  await expect(page.getByRole('button', { name: 'Send recovery link' })).toBeVisible()
})
test('explorer navigates folders, switches views and creates a folder', async ({ page }) => {
  const root = '00000000-0000-0000-0000-000000000001'
  const sub = '00000000-0000-0000-0000-000000000002'
  let created = false
  await page.route('**/api/v1/**', async route => {
    const url = new URL(route.request().url()); const path = url.pathname
    if (path.endsWith('/auth/csrf')) return route.fulfill({ json: { token: 'csrf' } })
    if (path.endsWith('/auth/refresh')) return route.fulfill({ json: { accessToken: 'test-only-token' } })
    if (path.endsWith('/users/me')) return route.fulfill({ json: { id: 'user', displayName: 'Alex Morgan', email: 'alex@example.com', theme: 'Light' } })
    if (path.endsWith('/drives/me')) return route.fulfill({ json: { id: 'drive', rootId: root, quotaBytes: 21474836480, usedBytes: 1024, reservedBytes: 0 } })
    if (path.endsWith('/notifications')) return route.fulfill({ json: [] })
    if (path.endsWith('/ancestors')) return route.fulfill({ json: [{ id: root, name: 'My Drive' }, ...(path.includes(sub) ? [{ id: sub, name: 'Projects' }] : [])] })
    if (path.endsWith('/folders') && route.request().method() === 'POST') { created = true; return route.fulfill({ status: 201, json: { id: sub, name: 'Projects' } }) }
    if (path.endsWith('/children')) return route.fulfill({ json: { items: created && path.includes(root) ? [{ id: sub, driveId: 'drive', parentId: root, kind: 'Folder', name: 'Projects', sizeBytes: null, mediaType: null, revision: 1, updatedAt: '2026-12-10T00:00:00Z', canEdit: true, isOwner: true }] : [], nextCursor: null } })
    return route.fulfill({ status: 404 })
  })
  await page.route('**/hubs/**', route => route.fulfill({ status: 503 }))
  await page.goto('/')
  await expect(page.getByRole('heading', { name: 'My Drive', exact: true })).toBeVisible()
  await expect(page.getByText('A fresh space for your next big idea')).toBeVisible()
  await page.getByRole('button', { name: 'New', exact: true }).click()
  await page.getByRole('textbox', { name: 'Name', exact: true }).fill('Projects')
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect(page.getByRole('button', { name: 'Projects', exact: true })).toBeVisible()
  await page.getByRole('button', { name: 'Grid view' }).click()
  await expect(page.locator('.file-grid')).toBeVisible()
  await page.screenshot({ path: 'test-results/explorer.png', fullPage: true })
  await page.getByRole('button', { name: 'Projects', exact: true }).click()
  await expect(page).toHaveURL(new RegExp(sub))
  await expect(page.getByText('A fresh space for your next big idea')).toBeVisible()
})
