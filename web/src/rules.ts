import { Component, computed, input, linkedSignal, output } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Icon } from './icon';
import { download, levels, Policy, Rule, rules, Severity } from './models';

@Component({
  selector:'ag-rules', imports:[FormsModule, Icon],
  template:`
    <div class="rule-bar panel">
      <div>
        <h2>Профілі перевірки</h2>
        <p>Профіль замінює поточну чернетку. Зміни діятимуть для наступного сканування.</p>
      </div>
      <div class="actions">
        <button class="btn" (click)="exportPolicy()"><ag-icon name="download"/> JSON</button>
        @if(editable()){
          <button class="btn primary" [disabled]="!valid() || busy()" (click)="save.emit(draft())"><ag-icon name="check"/>{{demo() ? 'Перевірити приклад' : 'Зберегти правила'}}</button>
        }
      </div>
      @if(editable()){
        <div class="presets">
          @for(p of presets;track p.label){<button class="pill" (click)="preset(p.keys)">{{p.label}}</button>}
          <button class="text-btn" (click)="draft.set(structured(policy()))">Скасувати зміни</button>
        </div>
      }
    </div>
    @if(!editable()){<div class="note"><ag-icon name="info"/>Змінювати правила можуть архітектор і адміністратор.</div>}
    @if(demo()){<div class="note"><ag-icon name="info"/>У деморежимі можна перевірити власний набір правил. Історія прикладу залишиться без змін.</div>}
    <fieldset class="panel rule-list" [disabled]="!editable() || busy()">
      @for(r of keys;track r){
        <div class="rule">
          <label class="switch"><input type="checkbox" [attr.aria-label]="rules[r][0]" [checked]="!!draft().rules[r]" (change)="toggle(r)"/><i></i></label>
          <div class="grow"><h3>{{rules[r][0]}}</h3><p>{{rules[r][1]}}</p></div>
          <select [attr.aria-label]="'Важливість — '+rules[r][0]" [disabled]="!draft().rules[r]" [ngModel]="draft().rules[r] || defaults().rules[r]" (ngModelChange)="level(r,$event)">
            @for(l of severities; track l){<option [value]="l">{{levels[l]}}</option>}
          </select>
        </div>
        @if(r==='Sync' && draft().rules.Sync){
          <div class="pair-block">
            <p>Без пар правило діє для всіх сервісів. Інакше заборонено лише вказані напрямки.</p>
            @for(pair of draft().syncPairs;track $index;let i=$index){
              <div class="pair">
                <input aria-label="Джерело виклику" placeholder="Звідки" maxlength="100" [ngModel]="pair.from" (ngModelChange)="pair.from=$event;refresh()" list="names"/>
                <ag-icon name="arrow"/>
                <input aria-label="Отримувач виклику" placeholder="Куди" maxlength="100" [ngModel]="pair.to" (ngModelChange)="pair.to=$event;refresh()" list="names"/>
                <button class="icon-btn" aria-label="Вилучити пару" (click)="draft().syncPairs.splice(i,1);refresh()"><ag-icon name="close"/></button>
              </div>
            }
            <datalist id="names">@for(n of names();track n){<option [value]="n"></option>}</datalist>
            @if(editable()){<button class="text-btn" (click)="draft().syncPairs.push({from:'',to:''});refresh()" [disabled]="draft().syncPairs.length>=100"><ag-icon name="plus"/> Додати пару</button>}
          </div>
        }
      }
    </fieldset>
    @if(!valid()){<p role="alert" class="danger">Увімкніть щонайменше одне правило та заповніть пари різних сервісів.</p>}
  `,
  styles:`
    .rule-bar{display:flex;flex-wrap:wrap;justify-content:space-between;align-items:center;padding:24px;gap:18px}
    .presets{display:flex;align-items:center;gap:10px;flex-wrap:wrap;width:100%}
    .pill{border:1px solid var(--border);padding:9px 16px;border-radius:20px;font-weight:550;font-size:13px}
    .pill:hover{background:var(--tint);border-color:var(--mint);color:var(--primary)}
    .rule-list{display:block;width:100%;margin:20px 0;padding:0;min-width:0}
    .rule{display:flex;align-items:center;gap:16px;padding:21px 24px}
    .rule:not(:first-child){border-top:1px solid var(--border)}
    .rule select{width:181px}
    p{margin:5px 0 0;color:var(--soft);font-size:13px;line-height:1.55}
    .pair-block{margin:0 24px 18px 78px;padding:12px 18px;background:var(--pale);border-radius:10px}
    .pair{display:flex;align-items:center;gap:10px;margin:12px 0}
    .pair input{min-width:0;max-width:230px}
    .text-btn{margin:8px 0}
    .switch{display:inline-flex;position:relative}
    .switch input{position:absolute;inset:0;opacity:0;margin:0;cursor:pointer;height:100%}
    .switch i{width:38px;height:22px;border-radius:20px;background:#c1ced9;padding:3px;pointer-events:none}
    .switch i:before{content:'';display:block;width:16px;height:16px;background:white;border-radius:50%}
    .switch input:checked+i{background:var(--primary)}
    .switch input:checked+i:before{margin-left:auto}
    .switch input:focus-visible+i{outline:2px solid var(--ink);outline-offset:3px}
    @media(max-width:700px){.rule{flex-wrap:wrap;padding:16px;gap:10px}.rule .grow{width:75%}.rule select{margin-left:48px}.pair-block{margin:0 10px 12px}.pair{gap:4px}}
  `
})
export class RuleEditor {
  policy=input.required<Policy>(); defaults=input.required<Policy>();
  names=input.required<string[]>(); editable=input.required<boolean>(); demo=input.required<boolean>(); busy=input(false);
  save=output<Policy>(); structured=(p:Policy)=>structuredClone(p);
  draft=linkedSignal(()=>structuredClone(this.policy()));
  valid=computed(()=>Object.keys(this.draft().rules).length>0 && this.draft().syncPairs.every(p=>
    p.from.trim() && p.to.trim() && p.from.trim()===p.from && p.to.trim()===p.to && p.from.toLowerCase()!==p.to.toLowerCase()));
  rules=rules; levels=levels;
  keys=Object.keys(rules) as Rule[];
  severities=Object.keys(levels) as Severity[];
  presets:{label:string,keys:Rule[]}[]=[
    {label:'Усі правила',keys:this.keys},
    {label:'Clean Architecture',keys:['Layers','Cycle','Boundary']},
    {label:'Event-Driven',keys:['Sync','Cycle']},
    {label:'DB-per-Service',keys:['Database','Layers']},
    {label:'AI-Ready API',keys:['Readiness','Boundary','Contract']}
  ];
  refresh(){this.draft.update(d=>({...d}));}
  preset(keys:Rule[]){this.draft.set({rules:Object.fromEntries(keys.map(k=>[k,this.defaults().rules[k]])),syncPairs:[]});}
  toggle(r:Rule){
    const d=this.draft();
    if(d.rules[r]) delete d.rules[r]; else d.rules[r]=this.defaults().rules[r];
    if(r==='Sync' && !d.rules.Sync) d.syncPairs=[];
    this.refresh();
  }
  level(r:Rule,value:Severity){this.draft().rules[r]=value;this.refresh();}
  exportPolicy(){download('archguard-rules',this.draft());}
}
