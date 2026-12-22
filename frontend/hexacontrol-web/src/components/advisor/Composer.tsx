import type { FormEvent, KeyboardEvent, RefObject } from 'react'
import type { DirectoryEntity } from '../../api/types'
import { PickerList, usePicker } from './EntityPicker'

export const MAX_CHARS = 2000
const LIST_ID = 'ad-picker-list'

/** The question box. Type @ to choose a person or group. The text is checked for obvious secrets by the page before it is sent. */
export function Composer({ value, onChange, onSend, onEntity, pending, warning, awaitingAnswer, inputRef }: {
  value: string; onChange: (v: string) => void; onSend: (v: string) => void; onEntity: (e: DirectoryEntity) => void; pending: boolean
  warning: string | null; awaitingAnswer: boolean; inputRef: RefObject<HTMLTextAreaElement | null>
}) {
  const picker = usePicker(value)
  const choose = (e: DirectoryEntity) => { onChange(picker.apply(e)); onEntity(e); inputRef.current?.focus() }
  const listOpen = picker.open && picker.options.length > 0

  const submit = (e: FormEvent) => { e.preventDefault(); onSend(value) }
  const onKey = (e: KeyboardEvent<HTMLTextAreaElement>) => {
    if (listOpen) {
      if (e.key === 'ArrowDown') { e.preventDefault(); picker.setActive((picker.active + 1) % picker.options.length); return }
      if (e.key === 'ArrowUp') { e.preventDefault(); picker.setActive((picker.active + picker.options.length - 1) % picker.options.length); return }
      if (e.key === 'Enter' || e.key === 'Tab') { e.preventDefault(); choose(picker.options[picker.active]); return }
    }
    if (e.key === 'Escape' && picker.open) { e.preventDefault(); picker.dismiss(); return }
    if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) { e.preventDefault(); onSend(value) }
  }
  return (
    <form className="ad-composer" onSubmit={submit}>
      {warning && <div className="ad-warn" role="alert">{warning}</div>}
      <div className="ad-input">
        <div className="ad-input-box">
          <textarea
            ref={inputRef}
            aria-label="Describe what you want to protect or improve"
            aria-controls={listOpen ? LIST_ID : undefined}
            aria-activedescendant={listOpen ? `${LIST_ID}-${picker.active}` : undefined}
            aria-autocomplete="list"
            value={value}
            rows={2}
            maxLength={MAX_CHARS}
            placeholder={awaitingAnswer ? 'Type your answer…' : 'Ask about your tenant, or type @ to pick a person or group…'}
            onChange={e => onChange(e.target.value)}
            onKeyDown={onKey}
          />
          <PickerList id={LIST_ID} picker={picker} onPick={choose} />
        </div>
        <button className="btn primary" type="submit" disabled={pending || !value.trim()}>Send</button>
      </div>
      <div className="ad-foot">
        <span>Enter to send · Shift+Enter for a new line · @ to pick a person{value.length > MAX_CHARS * 0.75 && ` · ${value.length}/${MAX_CHARS}`}</span>
        <span>AI can make mistakes. Every recommendation needs administrator review. Don’t paste passwords or personal data.</span>
      </div>
    </form>
  )
}
