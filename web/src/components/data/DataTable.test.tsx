import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'
import { getTaskStatus } from '../../lib/status'
import { DataTable, TableTime, TableToolbar, type DataTableColumn } from './DataTable'
import { statusColumn, updatedColumn } from './recordColumns'

interface Row {
  id: number
  name: string
}

const columns: Array<DataTableColumn<Row>> = [
  { key: 'id', header: 'ID', render: (row) => row.id },
  { key: 'name', header: '名称', render: (row) => row.name },
]

describe('DataTable', () => {
  it.each([
    ['task', 'push_failed', '推送失败', undefined],
    ['channel', 'paused', '暂停', undefined],
    ['node', 'online', '在线', '镜像更新时间'],
  ] as const)('%s 列保留状态域、时间表头和窄屏位置', (kind, status, label, header) => {
    const row = { status, updateTime: '2026-11-10T23:00:00Z' }
    render(
      <DataTable<typeof row>
        rows={[row]}
        rowKey={(item) => item.status}
        columns={[statusColumn(kind), updatedColumn(header)]}
      />,
    )
    expect(screen.getByRole('columnheader', { name: header ?? '更新时间' })).toBeVisible()
    expect(screen.getByRole('cell', { name: label })).toHaveAttribute('data-slot', 'status')
    const time = screen.getByTitle('2026/11/11 07:00:00')
    expect(time.closest('td')).toHaveAttribute('data-slot', 'time')
    expect(time).toHaveAttribute('datetime', row.updateTime)
  })

  it.each(['最近加工', '最近更新'])(
    '%s 从文章与作业的 updatedAt 取值，保留窄屏时间位置',
    (header) => {
      const row = { id: 4, updatedAt: '2026-11-10T23:00:00Z' }
      render(
        <DataTable<typeof row>
          rows={[row]}
          rowKey={(item) => item.id}
          columns={[updatedColumn(header)]}
        />,
      )
      expect(screen.getByRole('columnheader', { name: header })).toBeVisible()
      const time = screen.getByTitle('2026/11/11 07:00:00')
      expect(time.closest('td')).toHaveAttribute('data-slot', 'time')
      expect(time).toHaveAttribute('datetime', row.updatedAt)
    },
  )

  it('状态筛选回传服务端编码，选择全部清除筛选', async () => {
    const onChange = vi.fn()
    const user = userEvent.setup()
    render(
      <TableToolbar
        label="任务列表"
        icon="list"
        total={1200}
        filter={{
          options: ['running', 'run_failed'],
          value: 'running',
          labelFor: getTaskStatus,
          onChange,
        }}
      />,
    )
    const filter = screen.getByRole('combobox', { name: '状态' })
    expect(filter).toHaveDisplayValue('运行中')
    expect(screen.getByText('1,200')).toBeInTheDocument()
    await user.selectOptions(filter, '运行失败')
    await user.selectOptions(filter, '全部状态')
    expect(onChange).toHaveBeenNthCalledWith(1, 'run_failed')
    expect(onChange).toHaveBeenNthCalledWith(2, '')
  })

  it('更新时间保留原始 UTC 与本地绝对时间', () => {
    const { rerender } = render(<TableTime value="2026-11-10T23:00:00Z" />)
    const time = screen.getByTitle('2026/11/11 07:00:00')
    expect(time).toHaveAttribute('datetime', '2026-11-10T23:00:00Z')
    rerender(<TableTime value="2026-11-10T23:00:00Z" absolute />)
    expect(screen.getByText('2026/11/11 07:00:00')).toHaveAttribute('title', '2026-11-10T23:00:00Z')
  })

  it('renders headers and rows', () => {
    render(
      <DataTable
        columns={columns}
        rows={[{ id: 1, name: '渠道 A' }]}
        rowKey={(row) => row.id}
        ariaLabel="测试表格"
      />,
    )

    expect(screen.getByRole('table', { name: '测试表格' })).toBeInTheDocument()
    expect(screen.getByRole('columnheader', { name: 'ID' })).toBeInTheDocument()
    expect(screen.getByText('渠道 A')).toBeInTheDocument()
  })

  it('renders loading state before data is ready', () => {
    render(<DataTable columns={columns} rows={[]} rowKey={(row) => row.id} loading />)
    expect(screen.getByText('加载中…')).toBeInTheDocument()
  })

  it('renders empty state when no rows', () => {
    render(<DataTable columns={columns} rows={[]} rowKey={(row) => row.id} emptyTitle="空表" />)
    expect(screen.getByText('空表')).toBeInTheDocument()
  })

  it('handles row click', async () => {
    const onRowClick = vi.fn()
    render(
      <DataTable
        columns={columns}
        rows={[{ id: 1, name: '渠道 A' }]}
        rowKey={(row) => row.id}
        onRowClick={onRowClick}
      />,
    )

    await userEvent.click(screen.getByText('渠道 A'))
    expect(onRowClick).toHaveBeenCalledWith({ id: 1, name: '渠道 A' })
  })
})
