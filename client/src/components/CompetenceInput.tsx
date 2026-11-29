export function CompetenceInput({ value, onChange, label = 'Competência' }: { value: string; onChange: (value: string) => void; label?: string }) {
  return <input type="month" aria-label={label} required value={value} onChange={event => {
    if (/^\d{4}-\d{2}$/.test(event.target.value)) onChange(event.target.value)
  }} />
}
