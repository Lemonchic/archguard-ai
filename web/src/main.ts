import { Component, computed, ElementRef, HostListener, signal, viewChild } from '@angular/core';
import { bootstrapApplication } from '@angular/platform-browser';
import { FormsModule } from '@angular/forms';
import { NgTemplateOutlet } from '@angular/common';
import { HubConnection, HubConnectionBuilder, HttpTransportType, LogLevel } from '@microsoft/signalr';
import { Icon } from './icon';
import { Graph } from './graph';
import { RuleEditor } from './rules';
import { Account, api, Delta, download, Finding, levels, Metric, Mode, modes, Policy, Project,
  Report, Revision, Rule, rules, Scan, Severity, states, Workspace } from './models';

const navigation = [
  { id:'overview', title:'Огляд', icon:'grid' },
  { id:'map', title:'Карта сервісів', icon:'graph' },
  { id:'issues', title:'Порушення', icon:'issues' },
  { id:'readiness', title:'Готовність до ШІ', icon:'star' },
  { id:'history', title:'Історія сканувань', icon:'clock' },
  { id:'rules', title:'Правила', icon:'rules' },
  { id:'team', title:'Учасники', icon:'team' }
] as const;
type Page = typeof navigation[number]['id'];
type Modal = 'login'|'scan'|'project'|'issue'|'service'|'compare'|'account'|'export'|'progress'|'demo'|'';
const projectId = 'archguard.project';

@Component({
  selector:'ag-app', imports:[FormsModule, Icon, Graph, RuleEditor, NgTemplateOutlet],
  templateUrl:'./app.html'
})
class App {
  navigation=navigation;
  page=signal<Page>('overview');
  title=computed(()=>this.page()==='overview'?'Огляд архітектури':navigation.find(n=>n.id===this.page())!.title);
  menu=signal(false);
  modal=signal<Modal>('');
  modalTitles:Record<Modal,string>={'':'',login:'Вхід до ArchGuard',scan:'Нове сканування',account:'Новий учасник',project:'Новий проєкт',
    issue:'Деталі порушення',service:'Картка сервісу',export:'Експорт результатів',compare:'Порівняння версій',progress:'Хід сканування',demo:'Перевірка демопроєкту'};
  ruleLabel(rule:Rule){return rules[rule][0];}
  onBackdrop(e:MouseEvent){
    const dialog=this.dialog().nativeElement;
    if(e.target!==dialog)return;
    const b=dialog.getBoundingClientRect();
    if(e.clientX<b.left||e.clientX>b.right||e.clientY<b.top||e.clientY>b.bottom)this.close();
  }
  dialog=viewChild.required<ElementRef<HTMLDialogElement>>('dialog');
  error=signal(''); notice=signal(''); busy=signal(false); loading=signal(true);
  private timer?:number;
  user=signal<Workspace|null>(null);
  manage=computed(()=>this.user()?.role==='Architect'||this.user()?.role==='Admin');
  aiEnabled=computed(()=>!!this.user() && !['Mock','Disabled'].includes(this.user()!.provider));
  projects=signal<Project[]>([]);
  project=signal<Project|null>(null);
  demo=computed(()=>this.project()?.id==='demo');
  revisions=signal<Revision[]>([]);
  history=signal<Scan[]>([]);
  done=computed(()=>this.history().filter(s=>s.state==='Completed'));
  scan=signal<Scan|null>(null);
  report=signal<Report|null>(null);
  temporary=signal(false);
  active=signal<Scan|null>(null);
  progress=computed(()=> {
    const n=this.active()?.progress??0;
    return n<10?'У черзі':n<35?'Розбір коду':n<55?'Побудова графа':n<72?'Перевірка правил':
      n<92&&this.active()?.mode!=='Static'?'Аналіз контексту ШІ':'Збереження результатів';
  });
  rules=rules; levels=levels; modes=modes; states=states;
  severityKeys=Object.keys(levels) as Severity[];
  ruleKeys=Object.keys(rules) as Rule[];
  modeKeys=Object.keys(modes) as Mode[];
  roles={Admin:'Адміністратор',Developer:'Розробник',Architect:'Архітектор'};
  services=computed(()=>this.report()?.metrics.map(m=>m.name)??[]);
  service=signal<Metric|null>(null);
  selected=signal<Finding|null>(null);
  connections=computed(()=>this.report()?.model.facts.filter(f=>f.target && f.service!==f.target && f.kind!=='Controller')??[]);
  serviceLinks=computed(()=>this.connections().filter(f=>f.service===this.service()?.name || f.target===this.service()?.name));
  serviceIssues=computed(()=>this.report()?.findings.filter(f=>f.evidence.service===this.service()?.name)??[]);
  counts=computed(()=>this.severityKeys.map(k=>this.report()?.findings.filter(i=>i.severity===k).length??0));
  query=signal(''); severity=signal(''); filterRule=signal(''); filterService=signal('');
  filtered=computed(()=>{
    const q=this.query().trim().toLowerCase();
    return this.report()?.findings.filter(f=>(!this.severity() || f.severity===this.severity()) &&
      (!this.filterRule() || f.rule===this.filterRule()) && (!this.filterService() || f.evidence.service===this.filterService()) &&
      [f.message,f.evidence.name,f.evidence.service,f.evidence.at.file,rules[f.rule][0]].some(s=>s.toLowerCase().includes(q)))??[];
  });
  surface=computed(()=>{
    const facts=this.report()?.model.facts??[];
    return ['Dto','Endpoint'].map((kind,i)=>{
      const all=facts.filter(f=>f.kind===kind);
      return {title:i?'Описані операції API':'Типізовані поля DTO',total:all.length,
        good:all.filter(f=>i?f.documented:!/(?<![\w.])(?:object|dynamic|System\.Object|Object)\b/.test(f.value??'')).length};
    });
  });
  contextIssues=computed(()=>this.report()?.findings.filter(i=>i.rule==='Boundary'||i.rule==='Readiness')??[]);
  previous=computed(()=>this.done()[this.done().findIndex(s=>s.id===this.scan()?.id)+1]);
  trend=computed(()=>{
    const rows=this.done().slice(0,10).reverse();
    const max=Math.max(...rows.map(s=>s.debt??0),4);
    const top=Math.ceil(max/4/(max>20?5:1))*(max>20?5:1)*4;
    const points=rows.map((s,i)=>({s,x:rows.length===1?173:33+i*276/(rows.length-1),y:157-139*(s.debt??0)/top}));
    return {points,ticks:[0,1,2,3,4].map(k=>({v:k*top/4,y:157-139*k/4})),line:points.map(p=>p.x+','+p.y).join(' ')};
  });
  delta=signal<Delta|null>(null);
  before=''; after='';
  accounts=signal<Account[]>([]);
  login=''; password=''; role:Account['role']='Developer'; name='';
  source:'file'|'git'='file'; file:File|null=null; repository=''; mode:Mode='Static'; baseline='';
  roots:string[]=[]; chosen:string[]=[]; inspected=false; demoVersion=7;
  private hub?:HubConnection;
  private poll?:number;
  private watching='';
  private readonly dateFormat = new Intl.DateTimeFormat('uk-UA',{day:'2-digit',month:'short',hour:'2-digit',minute:'2-digit'});
  date(s:Scan){return s.created?this.dateFormat.format(new Date(s.created)):s.id;}
  short(s:Scan){return s.id.startsWith('v')?s.id:s.id.slice(0,7);}
  fileName(path:string){return path.split('/').pop();}
  formatDiff(v:number){return (v>0?'+':'')+v;}
  label(s:Scan){return s.created?this.date(s)+' · '+s.fileName:'Версія '+s.id;}

  constructor(){void this.load();}
  async run(work:()=>Promise<void>){
    if(this.busy()) return;
    this.busy.set(true); this.error.set('');
    try{await work();}
    catch(e){this.error.set(e instanceof Error && !(e instanceof TypeError)?e.message:'Немає зв’язку із сервером. Спробуйте ще раз.');}
    finally{this.busy.set(false);this.loading.set(false);}
  }
  async load(){
    await this.run(async()=>{
      if(sessionStorage.getItem('access')) await this.connect();
      else await this.showDemo();
      this.readHash();
    });
  }
  async showDemo(){
    this.stopWatching();
    if(!this.revisions().length) this.revisions.set(await api<Revision[]>('demo'));
    const rows=this.revisions().slice().reverse();
    this.project.set({id:'demo',name:'Mercury Shop',policy:rows[0].report.policy});
    this.history.set(rows.map(({version:v,report:r})=>({
      id:'v'+v,projectId:'demo',fileName:'Mercury-v'+v+'.zip',state:'Completed',progress:100,mode:r.mode,
      created:'',health:r.scores.health,readiness:r.scores.readiness,debt:r.scores.debt,issues:r.findings.length,roots:[]
    })));
    await this.select(this.history()[0]);
    this.reset();
  }
  private async connect(){
    this.user.set(await api<Workspace>('workspace'));
    this.projects.set(await api<Project[]>('projects'));
    const selected=this.projects().find(p=>p.id===localStorage.getItem(projectId))??this.projects()[0];
    if(selected) await this.pick(selected); else await this.pick(null);
  }
  @HostListener('window:sessionexpired')
  expire(){this.logout();this.show('login');}
  @HostListener('window:hashchange')
  readHash(){
    if(location.hash==='#content')return;
    const next=navigation.find(n=>n.id===location.hash.substring(1))?.id??'overview';
    this.page.set(next==='team'&&this.user()?.role!=='Admin'?'overview':next);
    this.menu.set(false);window.scrollTo(0,0);
    if(this.page()==='team' && this.user()?.role==='Admin') void this.listUsers();
  }
  nav(id:Page){this.close();this.menu.set(false);if(this.page()===id) window.scrollTo(0,0);else location.hash=id;}
  async listUsers(){try{this.accounts.set(await api<Account[]>('accounts'));}catch{this.error.set('Не вдалося завантажити учасників.');}}
  loginSubmit(){
    void this.run(async()=>{
      const login=await api<{token:string}>('login',{name:this.login,password:this.password});
      sessionStorage.setItem('access',login.token);
      this.password='';this.close();await this.connect();this.nav('overview');
      if(!this.projects().length && this.manage()) this.show('project');
    });
  }
  logout(){
    this.stopWatching();void this.hub?.stop();this.hub=undefined;
    sessionStorage.removeItem('access');localStorage.removeItem(projectId);
    this.projects.set([]);this.project.set(null);this.accounts.set([]);this.user.set(null);
    this.report.set(null);this.history.set([]);this.scan.set(null);this.nav('overview');
    void this.showDemo().catch(()=>this.error.set('Не вдалося відкрити приклад.'));
  }
  createProject(){
    void this.run(async()=>{
      const project=await api<Project>('projects',{name:this.name});
      this.projects.update(items=>[project,...items]);await this.pick(project);this.nav('overview');this.show('scan');
    });
  }
  addUser(){
    void this.run(async()=>{
      await api('accounts',{name:this.name,password:this.password,role:this.role});
      this.close();await this.listUsers();this.flash('Учасника додано.');
    });
  }
  switchTo(id:string){
    if(id==='new'){this.show('project');return;}
    void this.run(async()=>{if(id==='demo') await this.showDemo();else await this.pick(this.projects().find(p=>p.id===id)??null);this.nav('overview');});
  }
  async pick(p:Project|null){
    this.stopWatching();this.project.set(p);this.reset();this.scan.set(null);this.report.set(null);this.history.set([]);this.temporary.set(false);
    if(!p) return;
    localStorage.setItem(projectId,p.id);
    await this.refreshHistory();
    if(this.done().length) await this.select(this.done()[0]);
    const pending=this.history().find(s=>s.state==='Queued'||s.state==='Running');
    if(pending) this.watch(pending);
  }
  async refreshHistory(){
    const id=this.project()?.id;
    if(id && id!=='demo'){
      const rows=await api<Scan[]>('projects/'+id+'/scans');
      if(this.project()?.id===id) this.history.set(rows);
    }
  }
  async select(s:Scan){
    const r=this.demo()?this.revisions().find(v=>'v'+v.version===s.id)!.report:await api<Report>('scans/'+s.id+'/report');
    if(this.project()?.id!==s.projectId) return;
    this.report.set(r);this.temporary.set(false);this.scan.set(s);this.reset();
  }
  openScan(id:string){
    const s=this.done().find(row=>row.id===id);
    if(s) void this.run(async()=>{await this.select(s);this.nav('overview');});
  }
  openIssue(i:Finding){this.selected.set(i);this.show('issue');}
  openService(m:Metric){this.service.set(m);this.show('service');}
  reset(){this.query.set('');this.severity.set('');this.filterRule.set('');this.filterService.set('');}
  show(modal:Modal){
    if(modal==='account') this.role='Developer';
    this.error.set('');this.name='';this.password='';this.menu.set(false);
    if(modal==='scan' && this.demo()) modal='demo';
    if(modal==='scan' && this.active()) modal='progress';
    if(modal==='scan'){
      this.connectProgress();
      this.mode=this.aiEnabled()?'Hybrid':'Static';this.setSource('file');this.repository='';
      this.baseline=this.done().find(s=>!s.roots.length)?.id??'';
    }
    if(modal==='demo') this.demoVersion=Number(this.scan()?.id.slice(1)??7);
    this.modal.set(modal);
    const dialog=this.dialog().nativeElement;
    if(!dialog.open) dialog.showModal();
    dialog.scrollTop=0;
    requestAnimationFrame(()=>dialog.querySelector<HTMLElement>('[autofocus]')?.focus());
  }
  close(){
    this.dialog().nativeElement.close();this.modal.set('');this.error.set('');this.password='';this.file=null;
  }
  flash(message:string){
    this.notice.set(message);window.clearTimeout(this.timer);this.timer=window.setTimeout(()=>this.notice.set(''),4500);
  }
  setSource(source:'file'|'git'){
    this.source=source;this.file=null;this.inspected=false;this.roots=[];this.chosen=[];
    if(this.done().find(s=>s.id===this.baseline)?.roots.length) this.baseline='';
  }
  sameRoots(s:Scan){return s.roots.length===this.chosen.length && s.roots.every(path=>this.chosen.includes(path));}
  changeFile(file?:File){
    this.setSource('file');this.file=file??null;this.error.set('');
    if(file && file.size>20*1024*1024){this.file=null;this.error.set('Виберіть файл до 20 МіБ.');}
  }
  form(){
    const data=new FormData();
    if(this.source==='file' && this.file) data.append('file',this.file);
    if(this.source==='git') data.append('repository',this.repository);
    return data;
  }
  inspect(){void this.run(async()=>{
    const result=await api<{roots:string[]}>('inspect',this.form());
    this.roots=result.roots;this.chosen=[];this.inspected=true;
  });}
  startScan(){
    void this.run(async()=>{
      const p=this.project()!,form=this.form();
      form.append('mode',this.mode);form.append('roots',this.chosen.join('\n'));
      if(this.baseline) form.append('baselineId',this.baseline);
      const job=await api<Scan>('projects/'+p.id+'/scans',form);
      this.watch({...job,fileName:this.file?.name??this.repository,mode:this.mode});
      this.show('progress');this.file=null;
    });
  }
  private stopWatching(){window.clearTimeout(this.poll);this.watching='';this.active.set(null);}
  private connectProgress(){
    if(!this.hub){
      this.hub=new HubConnectionBuilder().withUrl('/hub/progress',{
        accessTokenFactory:()=>sessionStorage.getItem('access')??'',transport:HttpTransportType.LongPolling
      }).configureLogging(LogLevel.Error).withAutomaticReconnect().build();
      this.hub.on('Progress',(row:Scan)=>{
        if(row.id===this.watching) this.active.update(old=>old?{...old,...row}:row);
      });
    }
    if(this.hub.state==='Disconnected') void this.hub.start().catch(()=>{});
  }
  private watch(job:Scan){
    this.stopWatching();this.watching=job.id;this.active.set(job);
    this.connectProgress();
    const check=async()=>{
      try{
        const row=await api<Scan>('scans/'+job.id);
        if(this.watching!==job.id) return;
        this.active.set(row);
        if(row.state==='Completed'||row.state==='Failed'){
          await this.refreshHistory();
          if(this.watching!==job.id) return;
          const foreground=this.modal()==='progress';
          if(row.state==='Completed' && (foreground || !this.report() || (!this.modal() && this.page()==='overview')))
            await this.select(row);
          if(this.watching!==job.id) return;
          this.stopWatching();
          if(this.modal()==='progress') {
            if(row.state==='Completed') this.nav('overview');
            else this.close();
          }
          if(row.state==='Failed') this.error.set(row.error??'Сканування перервано.');
          else this.flash('Сканування завершено. Результати збережено в історії.');
          return;
        }
      }catch{if(this.watching===job.id)this.error.set('Відновлюємо зв’язок із сервером…');}
      if(this.watching===job.id) this.poll=window.setTimeout(check,1200);
    };
    void check();
  }
  compareWith(s:Scan){
    this.after=s.id;this.before=this.done()[this.done().indexOf(s)+1]?.id??this.done()[0].id;
    this.delta.set(null);this.show('compare');this.compare();
  }
  compare(){
    void this.run(async()=>{
      if(!this.demo()) this.delta.set(await api<Delta>('scans/'+this.after+'/compare/'+this.before));
      else {
        const get=(id:string)=>this.revisions().find(r=>'v'+r.version===id)!.report.findings;
        const key=(f:Finding)=>[f.rule,f.evidence.service,f.evidence.kind,f.evidence.name,f.evidence.target,f.evidence.value,f.evidence.at.file,f.previous].join('|');
        const removed=[...get(this.before)];
        const added=get(this.after).filter(f=>{
          const i=removed.findIndex(old=>key(old)===key(f));
          if(i<0) return true;
          removed.splice(i,1);return false;
        });
        this.delta.set({added,removed,unchanged:get(this.after).length-added.length});
      }
    });
  }
  savePolicy(policy:Policy){
    if(this.demo()) {this.demoVersion=Number(this.scan()!.id.slice(1));this.preview(policy);return;}
    void this.run(async()=>{
      const p=await api<Project>('projects/'+this.project()!.id+'/policy',policy,'PUT');
      this.projects.update(rows=>rows.map(row=>row.id===p.id?p:row));this.project.set(p);this.flash('Правила збережено для наступних сканувань.');
    });
  }
  preview(policy:Policy){
    void this.run(async()=>{
      const r=await api<Report>('demo/'+this.demoVersion+'/scan',policy);
      this.scan.set(this.done().find(s=>s.id==='v'+this.demoVersion)!);this.report.set(r);
      this.project.update(p=>({...p!,policy:r.policy}));this.temporary.set(true);this.reset();
      this.nav('overview');this.flash('Приклад перевірено за вибраними правилами.');
    });
  }
  exportJson(){download('archguard-'+this.scan()!.id,this.report());this.close();}
  print(){this.close();window.print();}
}

bootstrapApplication(App).catch(e=>console.error(e));
