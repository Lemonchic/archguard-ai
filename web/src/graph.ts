import { Component, computed, HostListener, input, output, signal } from '@angular/core';
import { Icon } from './icon';
import { Fact, Metric, Report } from './models';

const mercury: Record<string, number[]> = {
  Gateway:[89,158], Identity:[259,49], Orders:[361,158], Catalog:[255,267],
  Payments:[529,49], Notifications:[642,158], Inventory:[529,267]
};
const compact: Record<string, number[]> = {
  Gateway:[91,79], Identity:[318,79], Orders:[318,187], Catalog:[91,187],
  Payments:[324,312], Notifications:[133,422], Inventory:[91,312]
};

@Component({
  selector:'ag-graph', imports:[Icon],
  template:`
  <div class="canvas">
    <div class="zoom" aria-label="Масштаб карти">
      <button (click)="zoom.set(zoom()+0.25)" [disabled]="zoom()>=2.5" aria-label="Збільшити"><ag-icon name="plus"/></button>
      <button (click)="zoom.set(zoom()-0.25)" [disabled]="zoom()<=0.75" aria-label="Зменшити"><ag-icon name="minus"/></button>
      <button (click)="zoom.set(1)" aria-label="Скинути масштаб"><ag-icon name="expand"/></button>
    </div>
    <div class="graph-scroll" tabindex="0" aria-label="Карта сервісів. Виберіть вузол для перегляду деталей.">
      <svg [attr.viewBox]="'0 0 '+width()+' '+height()" [style.width.%]="100*zoom()"
        [style.minWidth.px]="(nodes().length>8?width():narrow()?0:530)*zoom()" [style.minHeight.px]="(nodes().length>8?height():230)*zoom()">
        <defs>
          @for(c of colors;track c) {
            <marker [id]="'arr-'+c.slice(1)" viewBox="0 0 10 10" refX="8.5" refY="5" markerWidth="6" markerHeight="6" orient="auto-start-reverse">
              <path d="M0 0 10 5 0 10 2.8 5Z" [attr.fill]="c"/>
            </marker>
          }
          <filter id="shadow" x="-20%" y="-30%" width="145%" height="170%">
            <feDropShadow dx="0" dy="2" stdDeviation="3" flood-color="#283d57" flood-opacity=".09"/>
          </filter>
        </defs>
        @for(e of links(); track e.key) {
          <g [attr.opacity]="!focus() || e.from===focus() || e.to===focus() ? 1 : 0.18">
            <title>{{e.from}} → {{e.to}} · {{e.types}}</title>
            <path [attr.d]="e.d" fill="none" [attr.stroke]="e.color" [attr.stroke-dasharray]="e.dash" stroke-width="2.1"
              [attr.marker-end]="'url(#arr-'+e.color.slice(1)+')'"/>
          </g>
        }
        @for(n of nodes();track n.m.name){
          <g [attr.transform]="'translate('+n.x+' '+n.y+')'" role="button" tabindex="0" [attr.aria-label]="n.m.name+' · '+n.count+' порушень'"
            (click)="choose.emit(n.m)" (keydown.enter)="choose.emit(n.m)" (keydown.space)="$event.preventDefault();choose.emit(n.m)"
            (focus)="focus.set(n.m.name)" (blur)="focus.set('')" (mouseenter)="focus.set(n.m.name)" (mouseleave)="focus.set('')" class="vertex">
            <title>{{n.m.name}} · {{n.count}} порушень</title>
            <rect class="node" x="-72" y="-24" width="144" height="48" rx="10" fill="white" filter="url(#shadow)" [attr.stroke]="n.count ? '#f0b5b1':'#d9e3eb'" stroke-width="1.3"/>
            <rect x="-62" y="-14" width="28" height="28" rx="7" [attr.fill]="n.tint"/>
            <path transform="translate(-58 -10) scale(.83)" d="m12 2 9 5v10l-9 5-9-5V7z M3 7l9 5 9-5m-9 5v10M7.5 4.5l9 5" fill="none" [attr.stroke]="n.ink" stroke-width="1.9" stroke-linejoin="round"/>
            <text x="-26" y="5" fill="#192b3f" [attr.font-size]="n.m.name.length>11?12:14" font-weight="620">{{n.m.name.length>14 ? n.m.name.slice(0,12)+'…' : n.m.name}}</text>
            @if(n.count){
              <circle cx="66" cy="-21" r="11" fill="#d94b51" stroke="white" stroke-width="2"/>
              <text x="66" y="-17" text-anchor="middle" fill="white" font-size="11.5" font-weight="700">{{n.count>99?'99+':n.count}}</text>
            }
          </g>
        }
      </svg>
    </div>
  </div>
  <div class="legend">
    <span><i></i>Залежність</span><span><i class="event"></i>Подія</span>
    <span><i class="bad"></i>Порушення</span><span><i class="store"></i>Чужа БД</span>
  </div>`,
  styles:`
    :host{display:flex;flex-direction:column;min-width:0;flex:1}
    .canvas{position:relative;flex:1;display:grid;min-width:0;grid-template-columns:100%;background:radial-gradient(#dce5eb .8px,transparent 1px) 0 0/16px 16px,#fbfcfe}
    .graph-scroll{overflow:auto;max-height:62vh;display:flex;align-items:safe center;justify-content:safe center}
    svg{display:block;flex-shrink:0;max-height:100%}
    .vertex{cursor:pointer;outline:none}
    .vertex:is(:focus,:hover) .node{stroke:#008572;stroke-width:2.5}
    .zoom{display:flex;position:absolute;z-index:1;right:10px;top:10px;background:white;border:1px solid #e1e7ec;border-radius:8px;box-shadow:0 2px 6px #12415908}
    .zoom button{font-size:15px;width:29px;height:29px;border-radius:7px;display:grid;place-items:center;color:#506077}
    .zoom button:hover{background:#e8f5f2}
    .legend,.legend span{display:flex;align-items:center}
    .legend{border-top:1px solid var(--border);gap:10px 24px;flex-wrap:wrap;font-size:12px;padding:15px 22px;color:var(--soft)}
    i{display:inline-block;width:20px;margin-right:7px;border-top:2px solid #98aabc}
    .bad{border-top:2px dashed #da4a54}.store{border-color:#d97b21}.event{border-top:2px dashed #10a487}
  `
})
export class Graph {
  report = input.required<Report>();
  choose = output<Metric>();
  focus = signal('');
  zoom = signal(1);
  narrow=signal(window.innerWidth<=600);
  @HostListener('window:resize') resize(){this.narrow.set(window.innerWidth<=600);}
  colors = ['#96aabe','#da4a54','#10a487','#d97b21'];
  columns = computed(()=>Math.ceil(Math.sqrt(this.report().metrics.length*1.6)));
  width = computed(()=>this.report().metrics.length<=8?(this.narrow()?412:732):this.columns()*196);
  height = computed(()=>this.report().metrics.length<=8?(this.narrow()?470:316):Math.ceil(this.report().metrics.length/this.columns())*118);
  nodes = computed(()=>{
    const r=this.report(), total=r.metrics.length;
    const preset=total===7 && r.metrics.every(m=>Object.hasOwn(mercury,m.name));
    const tones=[['#eeeaff','#7452d1'],['#e1f6f0','#0d987f'],['#e8efff','#426bd5'],['#fff0d9','#c87d19']];
    const hits=new Map<string,number>();
    for(const f of r.findings) hits.set(f.evidence.service,(hits.get(f.evidence.service)??0)+1);
    return r.metrics.map((m,i)=>{
      const [x,y]=preset?(this.narrow()?compact:mercury)[m.name]:total===1?[this.width()/2,this.height()/2]:
        total<=8&&this.narrow()?[96+(i%2)*220,80+Math.floor(i/2)*108]:total<=8?
        [366+273*Math.cos(2*Math.PI*i/total),158+114*Math.sin(2*Math.PI*i/total)]:
        [98+196*(i%this.columns()),59+118*Math.floor(i/this.columns())];
      const count=hits.get(m.name)??0;
      const [tint,ink]=tones[i%tones.length];
      return {x,y,m,count,tint,ink};
    });
  });
  links=computed(()=>{
    const r=this.report(), map=new Map(this.nodes().map(n=>[n.m.name,n]));
    const flags=new Set(r.findings.filter(i=>['Sync','Database'].includes(i.rule)).map(i=>JSON.stringify([i.evidence.service,i.evidence.target])));
    const pairs=new Map<string,Fact[]>();
    for(const f of r.model.facts) {
      if(!f.target || f.target===f.service || !map.has(f.target) || !map.has(f.service) || f.kind==='Controller') continue;
      const key=JSON.stringify([f.service,f.target]);
      if(!pairs.has(key)) pairs.set(key,[]);
      pairs.get(key)!.push(f);
    }
    return [...pairs].map(([key,facts])=>{
      const from=facts[0].service,to=facts[0].target!,a=map.get(from)!,b=map.get(to)!;
      const dx=b.x-a.x,dy=b.y-a.y,len=Math.hypot(dx,dy);
      const bend=pairs.has(JSON.stringify([to,from])) ? 37 : 0;
      const mx=(a.x+b.x)/2-bend*dy/len,my=(a.y+b.y)/2+bend*dx/len;
      const clip=(x:number,y:number)=>{
        const k=1/Math.max(Math.abs(mx-x)/75, Math.abs(my-y)/27);
        return (x+k*(mx-x))+','+(y+k*(my-y));
      };
      const types=[...new Set(facts.map(f=>f.kind))];
      const event=types.every(k=>k==='Event'), store=types.some(k=>['Sql','DbContext','Entity'].includes(k));
      const cycle=r.policy.rules.Cycle && r.components.some(c=>c.includes(from)&&c.includes(to)) && !event && !store;
      const index=store && flags.has(key)?3:event?2:flags.has(key)||cycle?1:0;
      return {key,from,to,types:types.join(', '),d:'M'+clip(a.x,a.y)+' Q'+mx+','+my+' '+clip(b.x,b.y),
        color:this.colors[index],dash:index===1?'6 4':event?'3 4':null};
    });
  });
}
