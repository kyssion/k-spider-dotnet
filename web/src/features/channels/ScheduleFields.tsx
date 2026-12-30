import { useState } from 'react'
import { Input } from '../../components/ui/Input'
import { Select } from '../../components/ui/Select'
import type { ScheduleDefaults } from './schedule'

/** 启用开关由父表单管理，单条试采可关闭调度。切换方式只改变当前可提交的字段。 */
interface ScheduleFieldsProps {
  schedule: ScheduleDefaults
  /** 未知配置需要展示原文，供操作者确认是否覆盖。 */
  original?: string
  enabled: boolean
  onEnabledChange: (enabled: boolean) => void
}

/** 日历和固定间隔互斥，隐藏的输入不进入 FormData。 */
export function ScheduleFields({
  schedule,
  original,
  enabled,
  onEnabledChange,
}: ScheduleFieldsProps) {
  const [calendar, setCalendar] = useState(schedule.cron !== undefined)
  return (
    <>
      {schedule.requiresConfirmation && (
        <label className="block break-all text-destructive">
          <input type="checkbox" required /> 确认替换无法识别的调度配置 {original}
        </label>
      )}
      <label className="block">
        <input
          type="checkbox"
          name="enabled"
          checked={enabled}
          onChange={(e) => onEnabledChange(e.target.checked)}
        />{' '}
        启用定时调度
      </label>
      <Select
        label="调度方式"
        value={calendar ? 'cron' : 'interval'}
        onChange={(e) => setCalendar(e.target.value === 'cron')}
      >
        <option value="interval">固定间隔</option>
        <option value="cron">日历调度</option>
      </Select>
      {calendar ? (
        <>
          <Input
            label="五段 cron"
            name="cron"
            required
            maxLength={256}
            defaultValue={schedule.cron}
            placeholder="0 9 * * 1-5"
            hint="分 时 日 月 星期，例如工作日 9 点为 0 9 * * 1-5。漏跑合并为一次。"
          />
          <Input
            label="IANA 时区"
            name="timezone"
            required
            defaultValue={schedule.timezone ?? 'Asia/Shanghai'}
          />
        </>
      ) : (
        <Input
          type="number"
          label="调度间隔（秒）"
          name="interval"
          min={1}
          max={2147483647}
          required={enabled}
          defaultValue={schedule.interval}
          hint="渠道启用且开启调度后才会定时建单"
        />
      )}
    </>
  )
}
