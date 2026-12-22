const paths = {
  home: 'M4 11.5 12 4l8 7.5M6 10v10h12V10M10 20v-6h4v6',
  calendar: 'M5 6h14v14H5zM5 10.5h14M9 3.5V8M15 3.5V8',
  swap: 'M4 8.5h15M15 4.5l4 4-4 4M20 15.5H5M9 11.5l-4 4 4 4',
  target: 'M12 3.5a8.5 8.5 0 1 0 0 17 8.5 8.5 0 0 0 0-17zM12 8a4 4 0 1 0 0 8 4 4 0 0 0 0-8zM12 11.9v.2',
  more: 'M4.5 12h1M11.5 12h1M18.5 12h1',
  bell: 'M6 16.5V11a6 6 0 0 1 12 0v5.5l1.5 2h-15zM10 21h4',
  eye: 'M2.5 12c2.2-4 5.5-6 9.5-6s7.3 2 9.5 6c-2.2 4-5.5 6-9.5 6s-7.3-2-9.5-6zM12 9.2a2.8 2.8 0 1 0 0 5.6 2.8 2.8 0 0 0 0-5.6z',
  eyeOff: 'M4 4l16 16M9.8 6.3c.7-.2 1.4-.3 2.2-.3 4 0 7.3 2 9.5 6-.8 1.4-1.7 2.6-2.8 3.5M15.5 17.4c-1.1.4-2.3.6-3.5.6-4 0-7.3-2-9.5-6 .9-1.7 2-3 3.4-4M10 10a2.8 2.8 0 0 0 4 4',
  plus: 'M12 5v14M5 12h14',
  close: 'M6.5 6.5l11 11M17.5 6.5l-11 11',
  chevron: 'm6 9 6 6 6-6',
  arrow: 'M5 12h14M13.5 6.5 19 12l-5.5 5.5',
  wallet: 'M4 7.5V17a2.5 2.5 0 0 0 2.5 2.5h13V8.5h-14A1.5 1.5 0 0 1 4 7a1.8 1.8 0 0 1 1.5-1.8l11-1.7v5M19.5 12h-4a2 2 0 0 0 0 4h4',
  cart: 'M3.5 5h2.5l2 10h9.5l2-7H7M9.5 19v.2M16 19v.2',
  food: 'M7 3.5V9a2.5 2.5 0 0 0 5 0V3.5M9.5 3.5v17M16.5 20.5v-17c-2 1.5-2.5 4.5-2.5 8.5h2.5',
  car: 'M4 16.5v-4l2-5.5h12l2 5.5v4zM4 12.5h16M6.5 16.5v2M17.5 16.5v2',
  health: 'M12 19.5 5 12.5a4.3 4.3 0 0 1 7-5 4.3 4.3 0 0 1 7 5z',
  school: 'M2.5 9.5 12 5l9.5 4.5L12 14zM6.5 11.5v5c3 2.5 8 2.5 11 0v-5',
  device: 'M4.5 5.5h15v10h-15zM9 19.5h6M12 15.5v4',
  document: 'M6.5 3.5h7l4 4v13h-11zM9.5 12h5M9.5 16h5',
  percent: 'm6 18 12-12M8 6.5a1.5 1.5 0 1 0 0 3 1.5 1.5 0 0 0 0-3zM16 14.5a1.5 1.5 0 1 0 0 3 1.5 1.5 0 0 0 0-3z',
  bag: 'M5.5 8h13l1 12h-15zM9 10.5V7a3 3 0 0 1 6 0v3.5',
  coin: 'M12 3.5a8.5 8.5 0 1 0 0 17 8.5 8.5 0 0 0 0-17zM12 7.5v9M9.5 10 12 7.5l2.5 2.5',
  work: 'M4 8h16v11.5H4zM9 8V5h6v3M4 13h16',
  card: 'M3.5 6h17v12.5h-17zM3.5 10h17M7 15h3',
  tag: 'M4 4h8l8 8-8 8-8-8zM8 8v.2',
  bars: 'M5 19.5v-6M10 19.5v-9M15 19.5V8M20 19.5v-15',
  trend: 'm3.5 16.5 5.5-6 4 3.5 7.5-8',
  alert: 'M12 4 2.8 19.5h18.4zM12 10v4.5M12 17v.2',
  notice: 'M12 3.5a8.5 8.5 0 1 0 0 17 8.5 8.5 0 0 0 0-17zM12 8v5M12 16v.2',
} as const

export type IconName = keyof typeof paths

/** Ícone de traço na cor do texto. É sempre decorativo: o nome acessível fica no elemento que o contém. */
export function Icon({ name }: { name: IconName }) {
  return <svg className="icon" viewBox="0 0 24 24" aria-hidden="true" focusable="false"><path d={paths[name]} /></svg>
}
