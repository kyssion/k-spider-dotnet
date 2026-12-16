import { render, screen } from '@testing-library/react'
import { expect, it } from 'vitest'
import userEvent from '@testing-library/user-event'
import { Select } from './Select'

it('选择器保留可访问名称和原生表单值', async () => {
  render(
    <form aria-label="配置">
      <Select label="渠道" name="channel" defaultValue="1">
        <option value="1">一</option>
        <option value="2">二</option>
      </Select>
    </form>,
  )
  const select = screen.getByRole('combobox', { name: '渠道' })
  expect(select).toHaveValue('1')
  await userEvent.setup().selectOptions(select, '2')
  expect(screen.getByRole('form')).toHaveFormValues({ channel: '2' })
})
