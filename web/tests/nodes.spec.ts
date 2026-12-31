import { test, expect } from '@playwright/test'

test('节点页展示节点状态', async ({ page }) => {
  // 当前连接数为零时仍应显示持久镜像，离线测试不向本机管理端请求目录。
  await page.route('**/api/crawler-adapters/catalog', (route) =>
    route.fulfill({
      json: { onlineCount: 0, reportedCount: 0, nodeLoads: [], executionNodes: [], items: [] },
    }),
  )
  await page.route('**/api/nodes', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify([
        {
          nodeId: '11111111-1111-1111-1111-111111111111',
          nodeType: 'crawler',
          status: 'online',
          deviceJson: '{"host":"node-1"}',
          extraJson: '{}',
          createTime: '2026-11-10T10:00:00Z',
          updateTime: '2026-11-10T11:00:00Z',
        },
      ]),
    }),
  )

  await page.goto('/nodes')

  await expect(page.getByText('暂无在线采集节点', { exact: true })).toBeVisible()
  await expect(page.getByRole('heading', { name: '节点' })).toBeVisible()
  await expect(page.getByText('在线', { exact: true })).toBeVisible()
})
