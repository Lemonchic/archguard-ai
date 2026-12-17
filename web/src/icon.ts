import { Component, input } from '@angular/core';

const paths: Record<string, string> = {
  grid: 'M3 3h7v7H3z M14 3h7v7h-7z M3 14h7v7H3z M14 14h7v7h-7z',
  graph: 'M9 3h6v5H9z M3 16h6v5H3z M15 16h6v5h-6z M12 8v4m-6 4v-4h12v4',
  issues: 'M10.3 4a2 2 0 0 1 3.4 0L22 18a2 2 0 0 1-1.7 3H3.7A2 2 0 0 1 2 18z M12 9v4m0 4h.01',
  star: 'm10 4 2.4 6.6L19 13l-6.6 2.4L10 22l-2.4-6.6L1 13l6.6-2.4z M19 2v6m-3-3h6',
  clock: 'M3 11a9 9 0 1 1 2 7M3 5v6h6 m3-4v5l3 2',
  rules: 'M3 6h4m4 0h10M3 12h10m4 0h4M3 18h3m4 0h11 M7 4h4v4H7z M13 10h4v4h-4z M6 16h4v4H6z',
  team: 'M3 21v-2a5 5 0 0 1 5-5h3a5 5 0 0 1 5 5v2 M13 7a4 4 0 1 1-8 0 4 4 0 1 1 8 0M17 4a4 4 0 0 1 0 7m1 4q4 1 4 6',
  code: 'm7 7-5 5 5 5m10-10 5 5-5 5M14 4l-4 16',
  external: 'M14 3h7v7m0-7L10 14M9 4H4v16h16v-5',
  plus: 'M12 5v14M5 12h14', minus:'M5 12h14', close:'M6 6l12 12M6 18 18 6',
  login: 'M14 3h6v18h-6M3 12h12m-5-5 5 5-5 5',
  out:'M10 3H4v18h6m-1-9h12m-5-5 5 5-5 5',
  down:'m6 9 6 6 6-6', right:'m9 6 6 6-6 6', left:'m15 6-6 6 6 6',
  arrow:'M4 12h16m-6-6 6 6-6 6', back:'M20 12H4m6 6-6-6 6-6',
  stack:'m12 2 10 5.5L12 13 2 7.5Z M2 12l10 5.5L22 12M2 16.5 12 22l10-5.5',
  cube: 'm12 2 9 5v10l-9 5-9-5V7z M3 7l9 5 9-5m-9 5v10M7.5 4.5l9 5',
  upload:'M12 16V3M7 8l5-5 5 5M4 15v5h16v-5', download:'M12 3v13m-5-5 5 5 5-5M4 16v5h16v-5',
  health:'M3 12h4l3-8 4 16 3-8h4',
  menu:'M3 6h18M3 12h18M3 18h18',
  check:'m4 12 5 5L20 6', ok:'M22 12a10 10 0 1 1-20 0 10 10 0 1 1 20 0m-15 0 3 3 7-7',
  search:'M18 10.5a7.5 7.5 0 1 1-15 0 7.5 7.5 0 1 1 15 0M16 16l5 5',
  info:'M22 12a10 10 0 1 1-20 0 10 10 0 1 1 20 0 M12 11v5m0-9v.1',
  file:'M6 2h8l5 5v15H5V2z M14 2v6h5M9 13h6m-6 4h4',
  compare:'M3 7h17m-5-5 5 5-5 5M21 17H4l5 5M4 17l5-5',
  expand:'M3 9V3h6M3 15v6h6M15 3h6v6M15 21h6v-6',
  filter:'M3 5h18l-7 8v6l-4 2v-8z',
  print:'M6 8V3h12v5M6 17H3V8h18v9h-3M6 14h12v7H6z M17 11h1',
  refresh:'M3 11a9 9 0 0 1 15-6l3 3V3m0 5h-6M21 13a9 9 0 0 1-15 6l-3-3v5m0-5h6',
  play:'M6 3.5 20 12 6 20.5Z', trend:'m3 17 6-7 4 4 8-9m-6 0h6v6',
  shield:'m12 2 8 3v6q0 7-8 11-8-4-8-11V5z M8 12l3 3 5-6',
  link:'m9 15 6-6m-5-1 3-3a4.2 4.2 0 0 1 6 6l-3 3m-2 2-3 3a4.2 4.2 0 0 1-6-6l3-3',
  bell:'M6 9a6 6 0 0 1 12 0v5l2 3H4l2-3z M10 20q2 2 4 0',
  eye:'M2 12q10-15 20 0-10 15-20 0 M15 12a3 3 0 1 1-6 0 3 3 0 1 1 6 0',
  copy:'M8 8h12v13H8z M4 16H3V3h12v1',
  database:'M20 6c0 5-16 5-16 0s16-5 16 0M4 6v12c0 5 16 5 16 0V6M4 12c0 5 16 5 16 0',
  cycle:'M6 6a8 8 0 0 1 13 6M18 18a8 8 0 0 1-13-6M16 9l3 3 3-3M2 15l3-3 3 3'
};

@Component({
  selector:'ag-icon',
  template:'<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path [attr.d]="paths[name()]"/></svg>',
  styles:':host{display:inline-flex;width:1em;height:1em;flex:none}svg{width:100%;height:100%}'
})
export class Icon {
  readonly paths = paths;
  readonly name = input.required<string>();
}
