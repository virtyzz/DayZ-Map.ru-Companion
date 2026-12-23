const one = (selector, root=document) => root.querySelector(selector);
const all = (selector, root=document) => [...root.querySelectorAll(selector)];
const esc = value => escapeHtml(String(value ?? ""));
const btn = (key,label,style="") => `<button type="button" class="action ${style}" data-ui="${key}">${esc(label)}</button>`;
const tag = (text,tone="") => `<span class="pill${tone?" "+tone:""}">${esc(text)}</span>`;
const panel = content => `<div class="panelbox">${content}</div>`;
const sendUi = (action, data={}) => post({type:"interface",action,...data});
const navigationNames = Object.fromEntries(navigation.flatMap(n=>n.tab?[n.tab]:n.tabs.map(([key,title])=>[key,n.label+" → "+title])));
const pageNames={...navigationNames};
for(const [,settings,label] of sectionLinks)pageNames[settings]=label+" → Настройки";
const layoutPieces={overview:"map",crosshair:"aim",wheel:"wheel",tasks:"tasks",performance:"fps"};
function layoutButton(page){
  const button=document.createElement("button");
  button.className="action";
  button.dataset.ui="arrange:"+layoutPieces[page];
  tool(button,"Настроить расположение в игре","M3 9V4h5 M16 4h5v5 M21 15v5h-5 M8 20H3v-5 M8 9h8v6H8z");
  return button.outerHTML;
}
const actions = {arrange:piece=>sendUi("liveLayout",{piece})};
const prefs = ()=>state.config.Interface;
const preference = (key,val)=>update(c=>c.Interface[key]=val);
const stamp = date=>date ? new Date(date).toLocaleString("ru-RU") : "нет данных";
function styleSidebar(){
  const nav=one("#nav");
  for(const [index,title] of [[7,"Приложение"],[4,"Инструменты"],[0,"Игровая сессия"]])
    nav.children[index]?.insertAdjacentHTML("beforebegin",`<div class="nav-label">${title}</div>`);
  if(!one(".footnote")) nav.insertAdjacentHTML("afterend",`<div class="footnote">
    <button type="button" class="action" data-ui="search" aria-label="Поиск по настройкам" aria-keyshortcuts="Control+k" title="Поиск по настройкам (Ctrl + K)">
      <svg class="icon" aria-hidden="true" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><circle cx="10.5" cy="10.5" r="7"/><path d="M16 16l5 5"/></svg>
      <span>Поиск   Ctrl + K</span>
    </button><span>Companion  v${esc(state.version)}</span></div>`);
  one('[data-nav-group="application"]').toggleAttribute("data-new",!!state.update?.IsUpdateAvailable);
  const css=document.documentElement.style;
  css.setProperty("--accent",prefs().Accent);
  css.setProperty("--accent-bg","color-mix(in srgb,var(--accent) 15%,#13191e)");
  css.setProperty("--accent-line","color-mix(in srgb,var(--accent) 45%,#13191e)");
  const zoom=Math.min(1.2,Math.max(.85,prefs().Scale/100));
  one("#layout").style.zoom=zoom;
  one("#layout").style.height=100/zoom+"vh";
}
let toastTimer,checkedAt,toastSource;
const failures = new Map();
function clearEditorError(){
  failures.delete(activeTab);
  if(one("#failure"))one("#failure").textContent="";
}
function reportFailure(message,source){
  failures.set(activeTab,{message,source});
  if(one("#failure"))one("#failure").textContent=message;
  one("#toast").classList.remove("success");
}
function notice(message,success=true,source){
  if(!state)return;
  if(!success)reportFailure(message,source);
  if(!prefs().Notifications)return;
  const t=one("#toast");
  toastSource=source;
  t.textContent=(success?"✓  ":"⚠  ")+message;
  t.classList.toggle("success",success);
  t.classList.add("show");
  clearTimeout(toastTimer);
  toastTimer=setTimeout(()=>t.classList.remove("show"),4000);
  if(prefs().Sounds)sendUi("sound");
}
function observeChanges(prev,next){
  if(next.update && JSON.stringify(prev?.update)!==JSON.stringify(next.update))checkedAt=Date.now();
  if(!prev)return;
  if(prev.account?.connectionError && prev.account.connectionError!==next.account?.connectionError){
    for(const [tab,error] of failures){
      if(error.source!=="connection")continue;
      if(tab===activeTab)clearEditorError();
      else failures.delete(tab);
    }
    if(toastSource==="connection"){
      clearTimeout(toastTimer);
      one("#toast").classList.remove("show");
      toastSource=undefined;
    }
  }
  if(prev.config.ActiveProfileId!==next.config.ActiveProfileId){undo=[];redo=[];lastEdit=0}
  if(next.playerPosition?.diagnostics?.CapturedAt!==prev.playerPosition?.diagnostics?.CapturedAt && activeTab==="position-settings" && next.playerPosition?.diagnostics){
    const result=next.playerPosition.diagnostics;
    notice(result.Message||"Проверка GPS",result.Recognized);
  }
  for(const key of ["treasures","account"]){
    const text=next[key]?.feedback;
    if(!text || text===prev[key]?.feedback)continue;
    if(key==="account" && text===next.account.connectionError)notice(text,false,"connection");
    else notice(text,!/ошиб|не удалось|остановлена|недоступ|отказ/i.test(text));
  }
  if(next.battlePass?.snapshot?.UpdatedAt!==prev.battlePass?.snapshot?.UpdatedAt)lastTasks=prev.battlePass?.snapshot?.Tasks || [];
}
const fieldHelp={
  "[data-position-interval]":"Как часто подтверждать позицию, пока персонаж стоит на месте.",
  "[data-position-keep-zoom]":"При центрировании карты сохранится выбранное приближение.",
  "[data-performance-check=ShowOnePercentLow]":"Частота кадров во время самых медленных 1% кадров помогает оценить просадки.",
  "[data-performance-check=ShowJitter]":"Изменение задержки между замерами пинга. Чем меньше, тем стабильнее связь.",
  "[data-performance-check=ColorByThresholds]":"Выберите границы, при которых показатели меняют цвет.",
  "[data-dayz-check=BlockWritesWhenDayZRunning]":"Защищает файл меток от одновременной записи игрой и компаньоном.",
  "[data-dayz-check=AllowDevelopmentOrigin]":"Нужно только для локальной версии сайта при разработке.",
  "[data-overlay-size]":"Область отрисовки ограничивает края изображения. Масштаб прицела меняется в редакторе расположения."
};
function enhancePage(editor){
  one(".scene-picker")?.remove();
  const heading=one("h1,h2",editor);
  heading.insertAdjacentHTML("beforeend",`<div class="bad intro" id="failure">${esc(failures.get(activeTab)?.message)}</div>`);
  const top=heading.closest(".section-tools")||heading;
  const add=html=>top.insertAdjacentHTML("afterend",html);
  const d=state.dayZ.status, p=state.playerPosition.settings, ui=state.interfaceData;
  switch(activeTab){
    case "player-position": positionPage(p);break;
    case "position-settings": positionPreview(p,ui);break;
    case "wheel": wheelPage(add);break;
    case "account":
      if(state.account.user){
        one("[data-account-action=refresh]").parentElement.insertAdjacentHTML("beforeend",btn("site","DayZ-Map.ru ↗"));
        one(".section").insertAdjacentHTML("beforeend",cloudPanel(true));
      }else add(`<div class="cluster">${btn("site","DayZ-Map.ru ↗")}</div>`);
      break;
    case "dayz": case "marker-settings": markersPage(add,d);break;
    case "performance": performancePage();break;
    case "performance-settings":
      add(panel('<div class="strip" id="metrics-preview"><h3>Предпросмотр</h3></div><div id="overlay" class="stage"></div><div id="thresholds"></div>'));
      scenePicker(one("#metrics-preview"));
      break;
    case "crosshair": case "profiles": sights();break;
    case "tasks": case "task-settings": tasksPage(add);break;
    case "treasures": case "treasure-settings": treasurePage(add);break;
    case "monitor": monitorPage(add);break;
    case "general":
      one('[data-command="exitApplication"]').parentNode.insertAdjacentHTML("beforebegin",preferencesPanel());break;
    case "hotkeys": keysPage(add);break;
    case "updates":
      add(panel(`<strong class="version">v${esc(state.version)}</strong>Последняя проверка · ${stamp(state.lastCheck||checkedAt)}${togglePref("AutoUpdate","Проверять автоматически")}`));
      const notes=one(".release-notes");
      if(notes?.parentNode.nextElementSibling?.classList.contains("actions"))notes.parentNode.before(notes.parentNode.nextElementSibling);
      break;
  }
  for(const [selector,tip] of Object.entries(fieldHelp)){
    const input=one(selector,editor);
    const label=input?.closest("label");
    if(!label)continue;
    const hint=document.createElement("span");
    hint.className="field-help";
    hint.tabIndex=0;
    hint.textContent="?";
    hint.setAttribute("aria-label",tip);
    hint.onclick=e=>{e.preventDefault();e.stopPropagation();hint.focus()};
    hint.onkeydown=e=>{if(e.key==="Escape")hint.blur()};
    input.before(hint);
  }
  all("[data-pref]").forEach(el=>el.onchange=()=>preference(el.dataset.pref,el.type==="checkbox"?el.checked:el.dataset.pref==="Scale"?Number(el.value):el.value));
}
document.addEventListener("click",event=>{
  const control=event.target.closest("[data-ui]");
  if(!control)return;
  const [key,arg]=control.dataset.ui.split(":");
  if(actions[key])actions[key](arg,control);else sendUi(key);
});
function gps(){
  const p=state.playerPosition.settings;
  const seconds=state.measured?Math.max(0,Math.floor((Date.now()-Date.parse(state.measured))/1000)):Infinity;
  const fresh=p.Enabled&&!p.Paused&&seconds<5&&Number.isFinite(p.LastX)&&Number.isFinite(p.LastZ);
  const age=Number.isFinite(seconds) ? (seconds<60 ? seconds+" с назад" : stamp(state.measured)) : "";
  return {fresh,age};
}
function refreshLive(){
  if(!state)return;
  const syncTime=one("#cloud-time");
  if(syncTime)syncTime.textContent="Синхронизация · "+stamp(state.account.lastSync);
  const g=gps(),p=state.playerPosition.settings,v=state.performance||{};
  const hasCoordinates=Number.isFinite(p.LastX)&&Number.isFinite(p.LastZ);
  const age=one("[data-age]");
  if(age){
    age.hidden=!hasCoordinates||!g.age;
    const precise=g.fresh&&Date.parse(state.preciseUntil)>Date.now();
    age.textContent=age.hidden?"":(precise?"LBmaster · ":"")+g.age;
  }
  const copy=one('[data-ui="copy"]');
  if(copy)copy.disabled=!hasCoordinates;
  const center=one('[data-ui="center"]');
  if(center)center.disabled=!g.fresh||!v.Server;
  if(one("#ready"))wheelStatus();
  if(one("#graphs"))drawGraphs();
  if(one("#overlay"))drawOverlay();
  if(one("#markers"))listMarkers();
}
setInterval(refreshLive,1000);
actions.copy=()=>sendUi("coordinates");
function positionPage(p){
  const pause=one("[data-position-paused]");
  if(pause)pause.closest("label").hidden=true;
  one("[data-player-position-last]").closest(".field").insertAdjacentHTML("beforeend",`<div class="cluster"><span class="limit" data-age></span>${pause?btn("pause",p.Paused?"Продолжить":"Приостановить"):""}${btn("copy","Копировать")}</div>`);
  const select=one("[data-position-visibility]");
  select.parentElement.hidden=true;
  select.parentElement.insertAdjacentHTML("afterend",`<h3>Видимость позиции</h3><div class="cluster">${[...select.options].map(o=>btn("visibility:"+o.value,o.text,o.selected?"chosen":"")).join("")}</div>`);
  if(p.Visibility==="public")select.closest(".field").querySelector(".limit").classList.add("warn");
}
actions.pause=()=>one("[data-position-paused]").click();
function changeValue(el,value){el.value=value;el.dispatchEvent(new Event("change",{bubbles:true}))}
actions.visibility=value=>changeValue(one("[data-position-visibility]"),value);
function validPositionNickname(value){
  const name=(value||"").trim(), length=Array.from(name).length;
  return length>=2 && length<=32 && !/[@\p{Cc}]/u.test(name) && /[\p{L}\p{Nd}]/u.test(name);
}
function editPositionNickname(target){
  if(one("dialog[open]"))return;
  const dialog=document.createElement("dialog");
  dialog.setAttribute("aria-labelledby","nickname-title");
  dialog.innerHTML='<h3 id="nickname-title">Укажите игровой никнейм</h3>'+
    '<div>Этот ник будет виден вам на карте и другим игрокам при передаче позиции. Его можно изменить в настройках позиции.</div>'+
    '<input type="text" data-nickname aria-label="Игровой никнейм" placeholder="Введите никнейм" autocomplete="off" spellcheck="false">'+
    '<div class="limit" role="status">От 2 до 32 символов. Добавьте хотя бы одну букву или цифру. Адреса почты и знак @ недопустимы.</div>'+
    '<div class="cluster"><button class="action" data-cancel>Отмена</button><button class="action primary" data-save></button></div>';
  const input=one("input",dialog), save=one("[data-save]",dialog);
  const previous=state.playerPosition.settings.MarkerName;
  if(validPositionNickname(previous))input.value=previous;
  if(target){
    const audience=document.createElement("strong");
    audience.textContent=target==="public"
      ?"Вашу позицию и ник увидят все пользователи сайта."
      :"Вашу позицию и ник увидят участники выбранных профилей.";
    input.before(audience);
  }
  save.textContent=target?"Сохранить и включить":"Сохранить";
  const validate=()=>save.disabled=!validPositionNickname(input.value);
  input.oninput=validate;
  validate();
  one("[data-cancel]",dialog).onclick=()=>dialog.close();
  input.onkeydown=e=>{
    if(e.key==="Enter"&&!e.isComposing){e.preventDefault();save.click()}
  };
  save.onclick=()=>{
    if(!validPositionNickname(input.value))return;
    clearTimeout(playerPositionSettingsTimer);
    const settings={...state.playerPosition.settings,MarkerName:input.value.trim()};
    if(target)settings.Visibility=target;
    state.playerPosition.settings=settings;
    state.playerPosition.requestedVisibility=null;
    post({type:"updatePlayerPositionSettings",settings,selectionChanged:false});
    dialog.close();
    render();
  };
  dialog.onclose=()=>{
    dialog.remove();
    syncSessionMapPlacement();
  };
  document.body.append(dialog);
  dialog.showModal();
  syncSessionMapPlacement();
  input.focus();
}
function positionPreview(p,ui){
  const block=one("[data-position-marker-block]");
  block.insertAdjacentHTML("afterbegin",`<div class="stage terrain" id="pin"></div>${btn("resetPin","Сбросить оформление")}`);
  function paint(){
    const shape=playerPositionShapes.find(s=>s.id===one("[data-position-shape]").value);
    one("#pin").innerHTML=`<span style="font-size:${Number(one("[data-position-size]").value)}px;color:${one("[data-position-color]").value};text-shadow:0 2px 3px #000">${esc(shape?.icon)}</span><b>${esc(p.MarkerName || "Я")}</b>`;
  }
  block.oninput=paint;paint();
  one("[data-player-position-ocr-result]").insertAdjacentHTML("beforebegin",`<div>Область GPS · ${ui.width?ui.width+" × "+ui.height+" px":"размер доступен при открытой игре"}</div>${ui.gps?`<img style="max-width:100%" alt="Последний снимок GPS" src="${ui.gps}">`:""}`);
}
actions.resetPin=()=>{
  for(const [key,val] of Object.entries({shape:"triangle",size:32,color:"#3498db"}))one(`[data-position-${key}]`).value=val;
  changeValue(one("[data-position-shape]"),"triangle");render();
};

let sector=0,markerFilter="";
function cloudPanel(list){
  const dest=state.treasures?.destination;
  if(!dest?.Maps?.length||!state.account.user)return "";
  const group=m=>{
    const profiles=dest.Profiles.filter(p=>p.MapId===m.Id);
    return `<section class="cloud-map"><h3>${esc(m.Name)}</h3>${profiles.map(p=>
      `<div class="cloud-profile"><span>${esc(p.Name)}</span>${tag(p.Writable?"Запись":"Чтение")}</div>`
    ).join("")||'<span class="limit">Профилей нет</span>'}</section>`;
  };
  return panel(`<div class="strip"><h3>Облачные профили</h3><button type="button" class="action cloud-add" title="Создать профиль" aria-label="Создать профиль" aria-expanded="false" aria-controls="new-cloud" data-ui="newCloud">+</button></div>${list?`<span id="cloud-time" class="limit">Синхронизация · ${stamp(state.account.lastSync)}</span>
    <div class="cloud-maps">${dest.Maps.map(group).join("")}</div>`:""}
    <form class="cluster" id="new-cloud" hidden><select name="map">${dest.Maps.map(m=>`<option value="${esc(m.Id)}">${esc(m.Name)}</option>`).join("")}</select><input name="titleField" type="text" required maxlength="80" placeholder="Название профиля"><button class="action" ${state.treasures.creatingProfile?"disabled":""}>Создать</button></form>`);
}
actions.newCloud=(_,button)=>{
  const form=one("#new-cloud");
  form.hidden=!form.hidden;
  button.setAttribute("aria-expanded",String(!form.hidden));
  button.title=form.hidden?"Создать профиль":"Свернуть форму";
  button.setAttribute("aria-label",button.title);
  button.textContent=form.hidden?"+":"−";
  if(!form.hidden)one("input",form).focus();
};
document.addEventListener("submit",e=>{
  if(e.target.id!=="new-cloud")return;
  e.preventDefault();
  const data=new FormData(e.target);
  document.activeElement.blur();
  if(data.get("titleField").trim())post({type:"treasure",action:"create-profile",mapId:data.get("map"),name:data.get("titleField").trim()});
});
function wheelMarker(index){
  return treasureMarkerTypes.find(m=>m.id===state.config.Wheel.Types[index])||treasureMarkerTypes[0];
}
function bindSectorPicker(input){
  const menu=one("#wheel-labels"), toggle=one("button",input.parentElement);
  const selected=wheelMarker(sector);
  let current=-1;
  function close(){
    menu.hidden=true;
    input.setAttribute("aria-expanded","false");
    input.removeAttribute("aria-activedescendant");
    current=-1;
  }
  function highlight(index){
    const options=menu.children;
    if(options[current])options[current].setAttribute("aria-selected","false");
    current=index;
    const item=options[index];
    if(!item)return;
    item.setAttribute("aria-selected","true");
    input.setAttribute("aria-activedescendant",item.id);
    item.scrollIntoView({block:"nearest"});
  }
  function open(filter=""){
    close();
    const matches=treasureMarkerTypes.filter(item=>item.name.toLowerCase().includes(filter.trim().toLowerCase()));
    if(!matches.length)return;
    menu.innerHTML=matches.map((item,i)=>`<div role="option" id="label-${i}" data-type="${item.id}">${treasureMarkerIcon(item.id,item.color)}${esc(item.name)}</div>`).join("");
    const box=input.getBoundingClientRect();
    const below=innerHeight-box.bottom;
    const above=below<230&&box.top>below;
    menu.classList.toggle("above",above);
    menu.style.maxHeight=Math.min(216,(above?box.top:below)-16)+"px";
    menu.hidden=false;
    menu.scrollTop=0;
    input.setAttribute("aria-expanded","true");
    highlight(filter ? 0 : matches.indexOf(selected));
  }
  function choose(item){
    close();
    input.value=item.textContent;
    if(item.dataset.type!==selected.id)update(c=>c.Wheel.Types[sector]=item.dataset.type);
  }
  input.onclick=()=>{input.select();open()};
  input.oninput=()=>open(input.value);
  input.onblur=()=>{close();input.value=selected.name};
  toggle.onmousedown=menu.onmousedown=e=>e.preventDefault();
  toggle.onclick=()=>{input.focus();if(menu.hidden)open();else close()};
  menu.onclick=e=>{const option=e.target.closest('[role="option"]');if(option)choose(option)};
  input.onkeydown=e=>{
    if(e.isComposing)return;
    if(e.key==="ArrowDown"||e.key==="ArrowUp"){
      if(menu.hidden)open();
      const n=menu.children.length;
      if(n)highlight(e.key==="ArrowDown"?(current+1)%n:current<=0?n-1:current-1);
    }else if(e.key==="Escape"){close();input.value=selected.name}
    else if(e.key==="Enter"){
      if(current>=0)choose(menu.children[current]);
      else input.blur();
    }else return;
    e.preventDefault();
    e.stopPropagation();
  };
}
function wheelPage(add){
  const w=state.config.Wheel;
  const point=(i,r)=>[180+r*Math.sin(i*Math.PI/4),180-r*Math.cos(i*Math.PI/4)];
  const shape=i=>`M${point(i-.5,174)} A174 174 0 0 1 ${point(i+.5,174)} L${point(i+.5,54)} A54 54 0 0 0 ${point(i-.5,54)}Z`;
  const shortcut=displayHotkey(w.Binding);
  const colorAt=i=>w.Colors[i]||wheelMarker(i).color;
  const slices=w.Labels.map((name,i)=>{
    const [x,y]=point(i,116);
    return `<path tabindex="0" role="button" aria-label="${i+1} · ${esc(name)}" class="${i===sector?"selected":""}" data-slice="${i}" aria-pressed="${i===sector}" d="${shape(i)}"><title>${esc(name)}</title></path><text x="${x}" y="${y+14}">${esc(name.length>11?name.slice(0,10)+"…":name)}</text><use class="dial-icon" x="${x-11}" y="${y-21}" width="22" height="22" href="#${wheelMarker(i).id}" style="color:${colorAt(i)}"/>`;
  }).join("");
  const first=one("[data-wheel-enabled]").closest("label");
  first.insertAdjacentHTML("afterend",panel(`<div id="ready" class="cluster"></div><div class="wheel-grid">
    <div class="dial"><svg viewBox="0 0 360 360">${slices}<path class="sector-border" aria-hidden="true" d="${shape(sector)}"/><text x="180" y="180" class="center" style="font-size:${Math.min(26,144/shortcut.length)}px">${esc(shortcut)}</text></svg></div>
    <div class="compact-stack"><h3>Сектор ${sector+1} · ${"↑↗→↘↓↙←↖"[sector]}</h3>
    <label for="wheel-name">Название метки</label>
    <input id="wheel-name" type="text" maxlength="300" value="${esc(w.Labels[sector])}" autocomplete="off">
    <label for="wheel-type">Тип метки</label>
    <div class="sector-picker">
      <span class="sector-icon">${treasureMarkerIcon(wheelMarker(sector).id,colorAt(sector))}</span>
      <input id="wheel-type" type="text" value="${esc(wheelMarker(sector).name)}" autocomplete="off"
        role="combobox" aria-autocomplete="list" aria-expanded="false" aria-controls="wheel-labels">
      <button type="button" aria-label="Выбрать тип метки" tabindex="-1">▾</button>
      <div id="wheel-labels" role="listbox" hidden></div>
    </div>
    <div class="cluster"><label class="cluster">Цвет метки <input type="color" id="wheel-color" value="${colorAt(sector)}"></label>
    <button class="action" id="wheel-color-reset" title="Вернуть цвет с карты" aria-label="Вернуть цвет с карты">↺</button></div>
    <div class="limit">Свой цвет применяется к значку и метке на карте. Перетащите сектор на другой, чтобы поменять их местами.</div><div id="wheel-test" class="cluster"><button type="button" class="action" data-wheel-reset>Вернуть метки по умолчанию</button></div></div></div>`));
  const dialTitle=one(".section > h2");
  if(dialTitle){
    const header=document.createElement("div");
    header.className="section-tools";
    dialTitle.replaceWith(header);
    header.append(dialTitle);
    header.insertAdjacentHTML("beforeend",`<div class="actions">${layoutButton("wheel")}${keyButton("wheel")}</div>`);
  }
  historyButtons(one(".section-tools .actions"));
  one("#wheel-test").prepend(one('[data-command="previewWheel"]'));
  const input=one("#wheel-name");
  bindSectorPicker(one("#wheel-type"));
  const swatch=one("#wheel-color"),symbol=one(".dial .selected").nextElementSibling.nextElementSibling;
  swatch.oninput=()=>{
    symbol.style.color=swatch.value;
    one(".sector-icon").innerHTML=treasureMarkerIcon(wheelMarker(sector).id,swatch.value);
  };
  swatch.onchange=()=>update(c=>c.Wheel.Colors[sector]=swatch.value);
  one("#wheel-color-reset").onclick=()=>update(c=>c.Wheel.Colors[sector]=null);
  input.onchange=e=>{
    const name=e.target.value.trim()||state.config.Wheel.Labels[sector];
    if(name===state.config.Wheel.Labels[sector]){input.value=name;return}
    input.value=name;
    one(".dial .selected").setAttribute("aria-label",`${sector+1} · ${name}`);
    one(".dial .selected").nextElementSibling.textContent=name.length>11?name.slice(0,10)+"…":name;
    one(".dial .selected title").textContent=name;
    update(c=>c.Wheel.Labels[sector]=name,{render:false});
  };

  const dial=one(".dial");
  let from;
  dial.onpointerdown=e=>{
    if(e.button!==0||!e.target.hasAttribute("data-slice"))return;
    e.preventDefault();
    from=e.target.dataset.slice;
    dial.setPointerCapture(e.pointerId);
  };
  dial.onpointermove=e=>{if(!from)return;one(".dial .over")?.classList.remove("over");document.elementFromPoint(e.clientX,e.clientY)?.closest("[data-slice]")?.classList.add("over")};
  dial.onpointercancel=()=>{from=null;one(".dial .over")?.classList.remove("over")};
  dial.onpointerup=e=>{
    const to=document.elementFromPoint(e.clientX,e.clientY)?.dataset.slice;
    if(!from||!to)return dial.onpointercancel();
    sector=+to;
    if(to===from)render();
    else update(c=>{for(const a of [c.Wheel.Labels,c.Wheel.Types,c.Wheel.Colors])[a[from],a[to]]=[a[to],a[from]]});
  };
  dial.onkeydown=e=>{
    if(!["Enter"," "].includes(e.key))return;
    e.preventDefault();
    sector=+e.target.dataset.slice;
    render();
    one(".dial .selected").focus({preventScroll:true});
  };
  const titles=all(".section > h3");
  for(const [i,t] of titles.entries()){
    const details=document.createElement("details");
    details.className="compact-disclosure";details.dataset.settingsDisclosure="dial"+i;
    details.open=expandedSettings.has("dial"+i);
    t.before(details);
    details.innerHTML=`<summary>${esc(t.textContent)}</summary><div class="compact-stack"></div>`;
    while(t.nextElementSibling&&t.nextElementSibling!==titles[i+1])details.lastChild.append(t.nextElementSibling);
    t.remove();
    if(!i)details.lastChild.insertAdjacentHTML("beforeend",cloudPanel(false));
  }
}
function wheelStatus(){
  const dest=state.treasures?.destination,w=state.config.Wheel;
  let map=state.performance?.MapName?.toLowerCase().replace(/[^a-z0-9]/g,"")||"";
  if(map.startsWith("chernarus"))map="cherno";
  const chosen=dest?.Profiles?.find(p=>p.Writable&&p.MapId===map&&p.Id===w.Profiles[dest.SessionId+":"+map]);
  const target=w.UseOverviewProfile?"Профиль из «Обзора»":chosen?.Name||(map?"Выбрать профиль":"Карты и профили");
  const html=(state.account.user?"":btn("go:account","Войти"))+(gps().fresh?"":btn("go:player-position","Проверить GPS"))+btn("target",target);
  if(one("#ready").dataset.html!==html){one("#ready").dataset.html=html;one("#ready").innerHTML=html}
}
actions.target=()=>reveal(one('[data-settings-disclosure="dial0"]'));
actions.mapSettings=()=>{
  selectEditorTab("general");
  render();
  reveal(one("[data-map-settings]"));
};
actions.go=tab=>{selectEditorTab(tab);render()};
function markersPage(add,d){
  if(activeTab==="dayz"){
    add(panel(`<div class="strip"><input id="filterMarker" type="text" placeholder="Поиск по меткам" value="${esc(markerFilter)}">${btn("sort",prefs().SortMarkersByDistance?"По расстоянию ↑":"По названию ↑")}</div><div id="markers" style="max-height:300px;overflow:auto"></div>`));
    one("#filterMarker").oninput=e=>{markerFilter=e.target.value;listMarkers()};
    const info=one(".settings-workspace .compact-control");
    if(info){info.insertAdjacentHTML("beforebegin",settingsDetails("markers-path","Путь к файлу",info.outerHTML+btn("path","Скопировать путь")));info.remove()}
  }else{
    one('[data-settings-disclosure="markers-backups"] .compact-stack').insertAdjacentHTML("afterbegin",panel(`<div class="strip">Копий · ${d.Backups.length} · ${mb(d.Backups.reduce((a,b)=>a+b.Size,0))}${btn("folder","Открыть папку")}</div>
    ${d.Backups.length?`<div class="cluster"><select id="backup">${d.Backups.map((b,i)=>`<option value="${i}">${stamp(b.LastWriteTime)} · ${mb(b.Size)}</option>`).join("")}</select>${btn("restore","Восстановить")}</div>`:""}`));
    if(d.Port)one('[data-settings-disclosure="markers-api"] .compact-stack').insertAdjacentHTML("afterbegin",btn("api","Копировать адрес API"));
  }
}
const mb=n=>(n/1048576).toFixed(2)+" МБ";
actions.restore=()=>sendUi("restore",{path:state.dayZ.status.Backups[+one("#backup").value].Path});
actions.sort=()=>{preference("SortMarkersByDistance",!prefs().SortMarkersByDistance)};
function listMarkers(){
  const d=state.dayZ.status,p=state.playerPosition.settings,live=gps().fresh;
  const list=one("[data-session-markers]");
  if(!list)return;
  list.classList.add("filtered-markers");
  const rows=all(".session-marker",list).map(el=>{
    const marker=d.SessionMarkers[Number(one("[data-session-marker-menu]",el).dataset.sessionMarkerMenu)];
    if(!marker){el.hidden=true;return null}
    const distance=Math.round(Math.hypot(marker.X-p.LastX,marker.Z-p.LastZ));
    return {el,marker,distance};
  }).filter(Boolean).sort((a,b)=>prefs().SortMarkersByDistance&&live?a.distance-b.distance:a.marker.Name.localeCompare(b.marker.Name,"ru"));
  let visible=0;
  rows.forEach(({el,marker,distance},index)=>{
    el.hidden=!marker.Name.toLowerCase().includes(markerFilter.toLowerCase());
    if(!el.hidden)visible++;
    el.style.order=index;
    if(!one(".distance",el))el.lastElementChild.insertAdjacentHTML("beforebegin",'<span class="distance"></span>');
    one(".distance",el).textContent=live?distance+" м":"";
  });
  one("#markers").textContent=rows.length?"Найдено "+visible+" из "+rows.length:"";
  one('[data-ui="sort"]').disabled=!live;
}
let samples=[],period=60,scene="dark",historyStart=0;
function sampleMetrics(v){
  const t=Date.now();
  if(samples.length&&samples.at(-1).server!==v.Server)samples=[];
  if(t-(samples.at(-1)?.t||0)<480)return;
  samples=samples.filter(s=>t-s.t<300000);
  samples.push({t,Fps:v.Fps,Ping:v.Ping,FrameTime:v.FrameTime,server:v.Server});
}
function metricColor(key,value,s){
  if(!s.ColorByThresholds||!Number.isFinite(value))return "var(--text)";
  return (key==="Ping"?value>=s.PingCritical:value<s.FpsCritical)?s.CriticalColor:(key==="Ping"?value>=s.PingWarning:value<s.FpsWarning)?s.WarningColor:s.GoodColor;
}
function performancePage(){
  const display={Fps:"FPS",Ping:"Пинг",FrameTime:"Кадр",OnePercentLow:"1% low",Jitter:"Колебания"};
  const hidden=prefs().HiddenMetrics||[];
  const switches=Object.entries(display).map(([k,t])=>{
    one('[data-performance-value="'+k+'"]').closest(".field").hidden=hidden.includes(k);
    return btn("metric:"+k,t,hidden.includes(k)?"":"chosen");
  }).join("");
  one(".compact-metrics").insertAdjacentHTML("beforebegin",settingsDetails("dashboard","Показатели на странице",'<div class="cluster">'+switches+'</div>'));
  one(".compact-metrics").insertAdjacentHTML("afterend",panel(`<div class="strip"><h3>За период</h3><div class="cluster">${[30,60,300].map(t=>btn("period:"+t,t<60?t+" с":t/60+" мин",t===period?"chosen":"")).join("")}${btn("resetStats","Сбросить")}</div></div><div id="graphs"></div><div class="limit" id="frame-stats"></div>`));
}
actions.metric=k=>{
  const hidden=prefs().HiddenMetrics||[];
  preference("HiddenMetrics",hidden.includes(k)?hidden.filter(x=>x!==k):[...hidden,k]);
};
actions.period=t=>{period=+t;render()};
actions.resetStats=()=>{samples=[];historyStart=Date.now();drawGraphs()};
function drawGraphs(){
  const now=Date.now(),s=state.dayZ.settings.Performance;
  const frameStats=samples.filter(x=>now-x.t<=period*1000&&Number.isFinite(x.FrameTime)).map(x=>x.FrameTime);
  one("#frame-stats").textContent=frameStats.length?"Кадр за период, мс · мин. "+Math.min(...frameStats).toFixed(1)+" · сред. "+(frameStats.reduce((a,b)=>a+b)/frameStats.length).toFixed(1)+" · макс. "+Math.max(...frameStats).toFixed(1):"";
  const points=samples.filter(x=>now-x.t<=period*1000);
  for(const key of ["Fps","Ping","OnePercentLow"])one(`[data-performance-value="${key}"]`).style.color=metricColor(key,state.performance?.[key],s);
  one("#graphs").innerHTML=["Fps","Ping"].map((key,i)=>{
    const nums=points.map(p=>p[key]).filter(Number.isFinite),max=Math.max(...nums),min=Math.min(...nums);
    let path="",last=0;
    for(const p of points){
      if(!Number.isFinite(p[key])){last=0;continue}
      path+=(p.t-last>3500?"M":"L")+(600-(now-p.t)*.6/period)+" "+(82-p[key]*76/Math.max(1,max))+" ";
      last=p.t;
    }
    const label=["FPS","Пинг, мс"][i];
    return `<div class="strip"><b>${label}</b><span class="limit">${nums.length?`Мин. ${min.toFixed(1)}　 Сред. ${(nums.reduce((a,b)=>a+b,0)/nums.length).toFixed(1)}　 Макс. ${max.toFixed(1)}`:""}</span></div><svg width="100%" height="86" viewBox="0 0 600 86" preserveAspectRatio="none"><path stroke="var(--soft)" d="M0 22H600 M0 52H600 M0 82H600"/><path stroke="var(--accent)" stroke-width="2" fill="none" d="${path}"/></svg>`;
  }).join("");
}
function scenePicker(header){
  header.insertAdjacentHTML("beforeend",`<label class="scene-picker">Фон
    <select><option value="dark">Тёмный</option><option value="light">Светлый</option><option value="game">Ландшафт</option>
    ${scene==="custom"?'<option value="custom">Снимок</option>':""}<option value="file">Снимок игры…</option></select></label>`);
  const picker=one(".scene-picker select");
  picker.value=scene;
  picker.onchange=()=>{
    if(picker.value==="file"){picker.value=scene;sendUi("background")}
    else actions.scene(picker.value);
  };
}
function setGameBackground(uri){
  const style=document.documentElement.style;
  style.setProperty("--game-image","url("+uri+")");
  scene="custom";render();
}
actions.scene=value=>{scene=value;render()};
function drawOverlay(){
  const s={...state.performanceDefaults,...state.dayZ.settings.Performance},v=state.performance||{};
  for(const el of all("[data-performance-color],[data-performance-number],[data-performance-check]")){
    const key=el.dataset.performanceColor||el.dataset.performanceNumber||el.dataset.performanceCheck;
    s[key]=el.type==="checkbox"?el.checked:["number","range"].includes(el.type)?Math.round(Number(el.value)):el.value;
  }
  const area=one("#overlay");area.dataset.scene=scene;
  const signature=JSON.stringify([s,v.Fps,v.Ping,v.OnePercentLow,v.FrameTime,v.Jitter,v.FrameTimeHistory]);
  if(area.dataset.signature===signature)return;
  area.dataset.signature=signature;
  sendUi("performancePreview",{style:s});
  one("[data-threshold-controls]").hidden=!s.ColorByThresholds;
  one("#thresholds").hidden=!s.ColorByThresholds;
  one("#thresholds").innerHTML='<div class="limit">Пример оформления · при отсутствии данных показаны образцы</div>'+["Fps","Ping"].map(k=>{
    const a=k==="Fps"?s.FpsCritical:s.PingWarning,b=k==="Fps"?s.FpsWarning:s.PingCritical,end=Math.max(b*1.25,k==="Fps"?144:300);
    const colors=[s.CriticalColor,s.WarningColor,s.GoodColor];if(k==="Ping")colors.reverse();
    return `<div style="padding-top:8px">${k==="Fps"?"FPS":"Пинг"}　0　·　${a}　·　${b}　·　${end}<div style="height:5px;border-radius:4px;background:linear-gradient(to right,${colors[0]} ${a/end*100}%,${colors[1]} ${a/end*100}% ${b/end*100}%,${colors[2]} ${b/end*100}%)"></div></div>`;
  }).join("");
}

let undo=[],redo=[],lastEdit=0,replaying=false;
const wheelUndo=[],wheelRedo=[];
const sectors=w=>({Labels:[...w.Labels],Types:[...w.Types],Colors:[...w.Colors]});
function recordEdit(prev,next){
  if(replaying)return;
  if(activeTab==="wheel"&&JSON.stringify(sectors(prev.Wheel))!==JSON.stringify(sectors(next.Wheel))){
    wheelUndo.push(sectors(prev.Wheel));
    if(wheelUndo.length>64)wheelUndo.shift();
    wheelRedo.length=0;
  }
  if(activeTab!=="crosshair")return;
  const before=activeProfile(prev),after=activeProfile(next);
  if(before.Id!==after.Id||JSON.stringify(before)===JSON.stringify(after))return;
  if(Date.now()-lastEdit>320||undo.at(-1)?.Id!==before.Id)undo.push(clone(before));
  if(undo.length>64)undo.shift();
  redo=[];lastEdit=Date.now();
}
function historyMove(source,target){
  const i=source.findLastIndex(p=>p.Id===profile().Id);
  if(i<0)return notice("История пуста");
  target.push(clone(profile()));lastEdit=0;
  replaying=true;
  try{updateProfile(p=>Object.assign(p,source.splice(i,1)[0]))}finally{replaying=false}
}
function wheelHistoryMove(source,target){
  if(!source.length)return notice("История пуста");
  target.push(sectors(state.config.Wheel));
  replaying=true;
  try{update(c=>Object.assign(c.Wheel,source.pop()))}finally{replaying=false}
}
actions.undo=()=>activeTab==="wheel"?wheelHistoryMove(wheelUndo,wheelRedo):historyMove(undo,redo);
actions.redo=()=>activeTab==="wheel"?wheelHistoryMove(wheelRedo,wheelUndo):historyMove(redo,undo);
function mini(p){
  const {R,G,B}=p.Color;
  const gap=Number(p.Gap)||0,len=gap+Number(p.Length);
  const dot=shapeIndex(p.DotShape,dotShapes);
  const mid=p.DotEnabled?`<text font-size="${Math.max(p.DotSize*2,7)}" x="0" y="1" text-anchor="middle" dominant-baseline="middle">${["●","■","◆","▲","♥","✚","★","⬢","⬟","×","🐾"][dot]||"●"}</text>`:"";
  return `<svg width="64" height="48" viewBox="-34 -34 68 68" style="color:rgb(${+R},${+G},${+B})"><g fill="currentColor" transform="rotate(${Number(p.CrosshairRotation)||0})">${p.CrosshairEnabled!==false?`<path stroke="currentColor" stroke-width="${+p.Thickness}" d="M-${len} 0H-${gap} M${gap} 0H${len} M0 ${gap}V${len} ${p.TShape?"":"M0 -"+len+"V-"+gap}"/>`:""}${mid}</g></svg>`;
}
function tool(el,title,path){
  el.title=title;
  el.setAttribute("aria-label",title);
  el.classList.add("icon-tool");
  el.innerHTML=`<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="${path}"/></svg>`;
}
function keyButton(keys){
  const button=document.createElement("button");
  button.className="action";
  button.dataset.tab="hotkeys";
  button.dataset.keys=keys;
  tool(button,"Горячие клавиши","M2 5h20v14H2z M6 9h.1 M10 9h.1 M14 9h.1 M18 9h.1 M6 12h.1 M10 12h.1 M14 12h.1 M18 12h.1 M8 15h8");
  return button.outerHTML;
}
function historyButtons(bar){
  bar.insertAdjacentHTML("afterbegin",btn("undo","")+btn("redo",""));
  tool(one("[data-ui=undo]",bar),"Отменить (Ctrl+Z)","M9 5l-6 6 6 6 M3 11h11q7 0 7 8");
  tool(one("[data-ui=redo]",bar),"Повторить (Ctrl+Y)","M15 5l6 6-6 6 M21 11H10q-7 0-7 8");
}
function sights(){
  const img=one("#preview");
  img.dataset.scene=scene;
  img.onpointerdown=null;img.style.cursor="";
  const bar=one(".section-tools .actions");
  if(activeTab==="profiles"){
    sendUi("thumbnails");
    const selected=selectedProfile();
    one("#profileName").addEventListener("input",e=>{
      const card=all("[data-profile-select]").find(el=>el.dataset.profileSelect===selected.Id);
      const textNode=[...card.childNodes].find(n=>n.nodeType===Node.TEXT_NODE&&n.textContent.trim());
      if(textNode)textNode.textContent=e.target.value.trim()||"Прицел";
    });
    all("[data-profile-select]").forEach((el,i)=>{
      const p=state.config.Profiles[i];
      el.insertAdjacentHTML("afterbegin",mini(p));
      if(p.Id===profile().Id)el.insertAdjacentHTML("beforeend",tag("Активный","active-label"));
    });
    one(".profile-list").insertAdjacentHTML("afterend",`<div class="cluster">${btn("activate",selected.Id===profile().Id?"Редактировать":"Активировать","primary")}${btn("shift:-1","↑")}${btn("shift:1","↓")}${btn("exportOne","Экспорт")}${btn("importProfile","Импорт")}</div>`);
    const tools=one('[data-profile="duplicate"]').parentNode;
    tools.before(one('[data-profile="add"]'));
    tools.insertAdjacentHTML("beforebegin",'<details class="compact-disclosure"><summary>⋯ Действия с выбранным профилем</summary></details>');
    tools.previousElementSibling.append(tools);
    tools.insertAdjacentHTML("afterbegin",btn("rename","Переименовать"));
    return;
  }
  historyButtons(bar);
  scenePicker(one(".preview-head"));
  for(const el of all("[data-preset]")){
    const p=clone(profile());applyPreset(p,el.dataset.preset);
    el.insertAdjacentHTML("afterbegin",mini(p));
  }
  all("[data-slider]").forEach(range=>{
    const key=range.dataset.slider;
    const label=one("label",range.closest(".field"));
    label.insertAdjacentHTML("beforeend",` <button type="button" class="action" style="padding:0 6px;min-height:20px" title="По умолчанию" data-ui="default:${key}">↺</button>`);
    if(range.max!=="255")return;
    const num=one("[data-number]",range.parentNode);
    num.hidden=true;
    num.insertAdjacentHTML("afterend",`<input class="number-input" type="number" aria-label="Прозрачность в процентах" min="0" max="100" value="${Math.round(range.value/2.55)}">`);
    const percent=num.nextElementSibling;
    label.append(" %");
    percent.onchange=()=>changeValue(num,Math.round(Math.max(0,Math.min(100,+percent.value))*2.55));
    range.oninput=()=>percent.value=Math.round(range.value/2.55);
  });
  {
    const picker=one("[data-color-all]");
    picker.closest("label").insertAdjacentHTML("afterend",`<div class="cluster">${prefs().Colors.filter(c=>/^#[\da-f]{6}$/i.test(c)).map(c=>`<button class="action" title="${c}" data-ui="swatch:${c}" style="background:${c};width:32px"></button>`).join("")}</div>`);
    all('input[type="color"]',one("#editor")).forEach(el=>el.addEventListener("change",()=>preference("Colors",[el.value,...prefs().Colors.filter(c=>c!==el.value)].slice(0,8))));
  }
  const ui=state.interfaceData;
  const imagePanel=one('[data-settings-disclosure="crosshair-image"]');
  one(".compact-stack",imagePanel).insertAdjacentHTML("afterbegin",`<div class="stage" style="border:1px dashed var(--accent-line)" id="drop">${ui.image?`<img width="80" src="${ui.image}"><b>${esc(ui.name)} · ${ui.imageWidth} × ${ui.imageHeight}</b>`:""}Перетащите PNG или JPEG сюда<div class="cluster">${btn("rotate:-90","↶ 90°")}${btn("rotate:90","↷ 90°")}${btn("zoom","100%")}</div></div>`);
  one('[data-image="center"]').textContent="Вращать вокруг центра";
  img.draggable=false;
  const cursor=()=>img.style.cursor=imagePanel.open&&profile().ImageLayer.Path?"move":"";
  imagePanel.addEventListener("toggle",cursor);cursor();
  img.onpointerdown=e=>{
    if(!imagePanel.open||!profile().ImageLayer.Path)return;
    img.setPointerCapture(e.pointerId);
    const {OffsetX,OffsetY}=profile().ImageLayer;
    img.onpointermove=ev=>{
      const dx=Math.round((ev.clientX-e.clientX)*img.naturalWidth/img.clientWidth);
      const dy=Math.round((ev.clientY-e.clientY)*img.naturalHeight/img.clientHeight);
      updateProfile(p=>{p.ImageLayer.OffsetX=Math.max(-500,Math.min(500,OffsetX+dx));p.ImageLayer.OffsetY=Math.max(-500,Math.min(500,OffsetY+dy))},{render:false,previewOnly:true});
    };
    img.onlostpointercapture=()=>{img.onpointermove=null;postConfig(state.config);render()};
  };
}
document.addEventListener("dragover",e=>e.preventDefault());
document.addEventListener("drop",e=>{
  e.preventDefault();
  if(activeTab!=="crosshair")return;
  const file=e.dataTransfer.files[0];
  if(!file||!["image/png","image/jpeg"].includes(file.type)||file.size>16777216)return notice("Выберите PNG или JPEG до 16 МБ",false);
  expandedSettings.add("crosshair-image");
  const reader=new FileReader();
  reader.onload=()=>sendUi("drop",{data:reader.result.split(",")[1]});
  reader.readAsDataURL(file);
});
actions.default=key=>updateProfile(p=>setPath(p,key,getPath(state.defaults,key)));
actions.rotate=angle=>updateProfile(p=>p.ImageLayer.Rotation=(p.ImageLayer.Rotation+360+Number(angle))%360);
actions.zoom=()=>updateProfile(p=>p.ImageLayer.ScalePercent=100);
actions.swatch=color=>{const el=one("[data-color-all]");el.value=color;el.dispatchEvent(new Event("input"));changeValue(el,color)};
actions.activate=()=>{const id=selectedProfile().Id;if(id===profile().Id)actions.go("crosshair");else update(c=>c.ActiveProfileId=id)};
actions.shift=step=>update(c=>{
  const list=c.Profiles,i=list.findIndex(p=>p.Id===selectedProfile().Id),j=i+Number(step);
  if(list[j])[list[i],list[j]]=[list[j],list[i]];
});
actions.rename=()=>{one("#profileName").focus();one("#profileName").select()};
actions.exportOne=()=>sendUi("exportProfile",{id:selectedProfile().Id});
function monitorPage(add){
  const screens=state.monitors.filter(m=>m.Bounds);
  if(!screens.length)return;
  const min=Math.min(...screens.map(m=>m.Bounds.Left)),top=Math.min(...screens.map(m=>m.Bounds.Top));
  const width=Math.max(...screens.map(m=>m.Bounds.Right))-min,height=Math.max(...screens.map(m=>m.Bounds.Bottom))-top;
  add(panel(`<div style="width:min(100%,${width/height*200}px);aspect-ratio:${width}/${height};position:relative;margin:auto">${screens.map(({Bounds:b,DeviceName,Scale,Primary},i)=>`<button data-ui="screen:${i}" class="action ${(state.config.TargetMonitorDeviceName?DeviceName===state.config.TargetMonitorDeviceName:Primary)?"chosen":""}" style="position:absolute;left:${(b.Left-min)*100/width}%;top:${(b.Top-top)*100/height}%;width:${b.Width*100/width}%;height:${b.Height*100/height}%;display:grid;place-content:center"><strong class="version">${i+1}</strong>${b.Width} × ${b.Height} · ${Scale}%</button>`).join("")}</div><div class="strip">${btn("identify","Определить мониторы")}<span class="limit">Размер окна ограничивает область рисования. Увеличьте её, если края прицела обрезаны.</span></div>`));
}
actions.screen=i=>changeValue(one("#monitorSelect"),state.monitors[i].DeviceName);
const bulk=new Set();
let captureFilter="all";
const captureGroup=c=>c.SentAt?"sent":c.Status==="Recognized"?"ready":["NeedsReview","Ambiguous"].includes(c.Status)?"review":"busy";
const captureMatches=c=>captureFilter==="all"||captureGroup(c)===captureFilter;
function treasurePage(add){
  const items=state.treasures.captures,ui=state.interfaceData;
  for(const id of bulk)if(!items.some(c=>c.Id===id))bulk.delete(id);
  const sent=items.filter(c=>c.SentAt).length;
  if(activeTab==="treasure-settings"){
    add(panel(`<h3>Снимки · ${ui.files||0} · ${mb(ui.bytes||0)}</h3>${settingRow("Удалять отправленные через",`<select id="retention">${[0,7,30,90,365].map(n=>`<option value="${n}" ${prefs().KeepDays===n?"selected":""}>${n?n+" дн.":"Хранить всегда"}</option>`).join("")}</select>`)}${btn("sent","Очистить отправленные · "+sent)}`));
    one("#retention").onchange=e=>{
      const days=Number(e.target.value);
      if(!days||confirm("Автоматически удалять отправленные захваты и PNG старше "+days+" дн. при открытом Companion?"))preference("KeepDays",days);else render();
    };
    return;
  }
  add(panel(`<div class="cluster">${Object.entries({all:"Все",review:"К проверке",ready:"Готовы",sent:"Отправлены"}).map(([k,t])=>btn("filter:"+k,t+" "+items.filter(c=>k==="all"||captureGroup(c)===k).length,k===captureFilter?"chosen":"")).join("")}</div>`));
  const heading=one("#capture-heading");
  heading.insertAdjacentHTML("beforeend",btn("bulk",""));
  const showSelection=()=>{
    const button=one('[data-ui="bulk"]');
    button.hidden=!bulk.size;
    button.textContent="Удалить выбранные · "+bulk.size;
  };
  showSelection();
  all("[data-bulk]").forEach(el=>{
    const c=items.find(i=>i.Id===el.dataset.bulk);
    one(".limit",el.nextElementSibling).className=c.Status==="Ambiguous"&&!c.SentAt?"pill bad":"pill";
    el.onchange=()=>{if(el.checked)bulk.add(c.Id);else bulk.delete(c.Id);showSelection()};
  });
  const name=one("[data-treasure-template-name]");
  if(name){
    name.closest(".field").insertAdjacentHTML("beforeend",'<div id="mapLabel" class="stage terrain"></div>');
    const repaint=()=>one("#mapLabel").innerHTML=`<div class="cluster" style="background:#131a1dbb;padding:6px;border-radius:6px">${treasureMarkerIcon(one("[data-treasure-template-type]").value,one("[data-treasure-template-color]").value)}${esc(name.value||"Клад")}</div>`;
    name.closest(".field").addEventListener("input",repaint);repaint();
  }
}
actions.filter=k=>{captureFilter=k;render()};
actions.bulk=()=>{if(bulk.size)post({type:"treasure",action:"clearSelected",ids:[...bulk]})};
actions.sent=()=>post({type:"treasure",action:"clearSent"});


let lastTasks=[],category="";
const progress=(value,max)=>`<progress value="${Math.min(max,value)}" max="${Math.max(1,max)}"></progress>`;
function tasksPage(add){
  const bp=state.battlePass,s=bp.settings;
  if(activeTab==="task-settings"){
    const rows=battlePassSections.map(({key,name})=>{
      const scan=s[key+"Scan"],layout=scan.UseShared?s.OcrLayout:scan.OcrLayout;
      const pages=scan.UseShared?s.SharedPageCount:scan.PageCount;
      const own=Object.values(scan.Pages||{}).filter(x=>!x.UseSection).length;
      const valid=layout?.Tasks?.length&&layout.Tasks.every(t=>t.Title?.Width>0&&t.Progress?.Width>0);
      return `<div class="strip"><strong>${name} · ${pages} стр.</strong>${scan.UseShared?"Общие зоны и число страниц":"Свои параметры"}${own?" · исключений "+own:""}${tag(valid?"Зоны заданы":"Проверить",valid?"":"attention")}</div>`;
    }).join("");
    const options=battlePassSections.map(t=>`<option value="${t.key}">${t.name}</option>`).join("");
    const sample=bp.snapshot.Tasks.find(t=>!t.Completed);
    const sampleProgress=sample?.ProgressText?.match(/(\d+)\s*\/\s*(\d+)/);
    one('[data-settings-disclosure="tasks-overlay"] .compact-stack').insertAdjacentHTML("afterbegin",`<div class="stage terrain"><div id="bpPreview" style="background:#11181c;padding:12px;min-width:50%"><b>${esc(sample?.Title||"Пример задания")}</b> · ${esc(sample?.ProgressText||"7 / 10")}${sampleProgress?progress(+sampleProgress[1],+sampleProgress[2]):progress(7,10)}</div></div>`);
    one('[data-settings-disclosure="tasks-scan-layout"] .compact-stack').insertAdjacentHTML("afterbegin",panel(rows+`<div class="cluster"><select id="from">${options}</select> → <select id="to">${options}</select>${btn("copyScan","Копировать")}</div><div class="stage"><svg id="zones" width="100%" viewBox="0 0 640 360"></svg></div>`));
    one("#to").selectedIndex=1;
    one("#from").addEventListener("change",()=>paint());
    const paint=()=>{
      const scan=s[one("#from").value+"Scan"];
      const layout=scan.UseShared?s.OcrLayout:scan.OcrLayout;
      one("#zones").innerHTML=(layout?.Tasks||[]).flatMap(t=>["Title","Progress","Status","Experience","Description"].map((k,i)=>{
        const z=t[k];if(!z)return "";
        return `<rect x="${z.X*640}" y="${z.Y*360}" width="${z.Width*640}" height="${z.Height*360}" fill="none" stroke="${["lime","orange","red","pink","cyan"][i]}"/>`;
      })).join("");
      const box=one("#bpPreview");
      box.style.width=(s.Width??360)+"px";
      box.style.maxWidth="100%";
      box.style.maxHeight=(s.Height??470)+"px";
      box.style.color=one('input[type=color]',one("#editor"))?.value||s.AccentColor;
      box.style.opacity=(one('[data-bp-number="Opacity"]')?.value??s.Opacity)/255;
      box.style.fontSize=(one('[data-bp-number="FontSize"]')?.value??s.FontSize??14)+"px";
    };
    one(".section").addEventListener("input",paint);paint();
    return;
  }
  category=prefs().TaskCategory||"Daily";
  const personal=category==="Manual";
  const tasks=personal?bp.manualTasks.map(t=>({...t,Completed:t.Current>=t.Target,ProgressText:t.Current+" / "+t.Target})):bp.snapshot.Tasks.filter(t=>t.Section===category);
  const completed=tasks.filter(t=>t.Completed).length;
  const percent=tasks.length?Math.round(completed/tasks.length*100):0;
  const list=tasks.filter(t=>!prefs().HideCompletedTasks||!t.Completed).map(t=>{
    const numbers=t.ProgressText?.match(/(\d+)\s*\/\s*(\d+)/);
    const old=lastTasks.find(o=>o.Section===t.Section&&o.Number===t.Number&&o.Slot===t.Slot);
    const badge=personal?"":!old&&lastTasks.length?tag("Новое"):old&&(old.ProgressText!==t.ProgressText||old.Title!==t.Title||old.Completed!==t.Completed)?tag("Изменено"):"";
    return `<div><div class="strip"><b>${esc(t.Title)}</b>${badge}${tag(t.Completed?"Готово":t.ProgressText||"В процессе")}</div><small>${esc(t.PageName)}</small>${numbers?progress(+numbers[1],+numbers[2]):""}</div>`;
  }).join("");
  add(panel(`<div class="cluster">${[...battlePassSections,{key:"Manual",name:"Личные"}].map(t=>btn("category:"+t.key,t.name,category===t.key?"chosen":"")).join("")}</div><div class="strip"><strong>Выполнено ${completed} из ${tasks.length} · ${percent}%</strong>${btn("done",prefs().HideCompletedTasks?"Показать все":"Скрыть выполненные")}</div>${progress(percent,100)}${list||'<span class="limit">Нет заданий для показа</span>'}<div class="strip">${bp.snapshot.UpdatedAt?"Сканирование · "+stamp(bp.snapshot.UpdatedAt):""}${prefs().LastScan?btn("repeat","Повторить сканирование"):""}</div>`));
  one("[data-bp-scan-row]").closest(".field").nextElementSibling.remove();
  for(const row of all("[data-bp-scan-row]")){
    const key=row.dataset.bpScanRow,select=one("select",row);
    if(select&&prefs().Pages?.[key]<=select.options.length)select.value=prefs().Pages[key];
    if(select)select.addEventListener("change",()=>update(c=>c.Interface.Pages[key]=+select.value,{render:false}));
    one("button",row).addEventListener("click",()=>update(c=>{c.Interface.LastScan=key;c.Interface.TaskCategory=key}));
  }
  if(personal)one(".settings-workspace").prepend(one(".settings-side"));
}
actions.repeat=()=>all("[data-bp-scan-row]").find(el=>el.dataset.bpScanRow===prefs().LastScan)?.querySelector("button").click();
actions.category=k=>preference("TaskCategory",k);
actions.done=()=>{preference("HideCompletedTasks",!prefs().HideCompletedTasks)};
actions.copyScan=()=>{
  const from=one("#from").value,to=one("#to").value;
  if(from!==to&&confirm("Заменить параметры целевой категории и её страниц?"))updateBattlePass(s=>s[to+"Scan"]=clone(s[from+"Scan"]));
};
function guardSharing(e){
  if(e.target.matches("[data-bp-share-all]")||e.target.matches("[data-bp-sharing],[data-bp-page-sharing]")&&["shared","section"].includes(e.target.value)){
    if(!confirm("Использовать общие параметры вместо индивидуальных?")){e.stopImmediatePropagation();render()}
  }
}
document.addEventListener("change",guardSharing,true);
document.addEventListener("click",e=>{if(e.target.matches("[data-bp-share-all]"))guardSharing(e)},true);
function keysPage(add){
  const rows=all(".key-row"),keys=Object.assign({},...Object.values(keyGroups).map(([,entries])=>entries));
  const names=Object.keys(keys),shortcut=k=>displayHotkey(bindingFor(state.config,k));
  add(`<div class="strip"><input id="keySearch" type="text" placeholder="Поиск действия"><label class="cluster">Конфликты <input type="checkbox" id="conflicts"></label>Назначено ${names.filter(k=>shortcut(k)!=="Отключено").length} из ${names.length}</div>`);
  for(const row of rows){
    const button=one("[data-hotkey]",row),key=button?.dataset.hotkey||"Wheel";
    row.dataset.key=key;
    if(button&&hotkeyCapture!==key)button.innerHTML=shortcut(key).split(/\+(?=.)/).map(x=>`<kbd>${esc(x.trim())}</kbd>`).join("+");
    for(const el of all("[data-hotkey-clear],[data-hotkey-default]",row)){
      el.title=el.textContent;el.setAttribute("aria-label",el.title);el.textContent=el.hasAttribute("data-hotkey-clear")?"×":"↺";
    }
    const warn=one(".hotkey-warning",row);
    if(warn&&shortcut(key)!=="Отключено")for(const other of names.filter(k=>key!==k&&shortcut(k)===shortcut(key))){
      const group=Object.values(keyGroups).find(([,entries])=>entries[other])[0];
      warn.insertAdjacentHTML("beforeend",btn("jump:"+other,group+" → "+keys[other]));
    }
  }
  function filter(){
    for(const row of rows)row.hidden=!keys[row.dataset.key].toLowerCase().includes(one("#keySearch").value.toLowerCase())||one("#conflicts").checked&&!one(".hotkey-warning",row);
    all("details",one("#editor")).forEach(d=>{d.hidden=!one(".key-row:not([hidden])",d);d.open=!d.hidden});
  }
  one("#keySearch").oninput=filter;one("#conflicts").onchange=filter;
}
actions.jump=key=>{one("#keySearch").value="";one("#conflicts").checked=false;one("#keySearch").oninput();reveal(one(`[data-key="${key}"]`))};
function togglePref(key,title){return settingRow(title,`<input type="checkbox" data-pref="${key}" ${prefs()[key]?"checked":""}>`)}
function preferencesPanel(){
  const p={...prefs()};
  if(p.Home==="image")p.Home="crosshair";
  const homeOptions={...navigationNames};
  if(pageNames[p.Home])homeOptions[p.Home]=pageNames[p.Home];
  const select=(key,obj)=>`<select data-pref="${key}">${Object.entries(obj).map(([v,t])=>`<option value="${v}" ${String(p[key])===v?"selected":""}>${esc(t)}</option>`).join("")}</select>`;
  return panel(`<h3>Окно и интерфейс</h3>${togglePref("ExitOnClose","Завершать приложение при закрытии окна")}${settingRow("Начальная вкладка",select("Home",homeOptions))}${settingRow("Масштаб",select("Scale",{85:"85%",90:"90%",100:"100%",110:"110%",120:"120%"}))}${settingRow("Акцентный цвет",`<input type="color" data-pref="Accent" value="${esc(p.Accent)}">`)}${togglePref("Notifications","Всплывающие уведомления")}${togglePref("Sounds","Звуки уведомлений")}`)+panel(`<h3>Конфигурация</h3><div class="cluster">${btn("export","Экспорт")}${btn("import","Импорт")}${btn("backup","Резервная копия")}${btn("configFolder","Папка настроек")}<button class="action" data-command="openRuntimeLog">Открыть журнал</button></div><div class="limit">JSON содержит настройки и пути к изображениям. Сами изображения, снимки и данные входа в него не входят.</div>`);
}
function diagnosticsPage(){
  const d=state.dayZ.status,u=state.interfaceData,p=state.playerPosition.settings;
  const row=(title,good,yes,no,tab)=>`<div class="diagnostic-row">${btn("go:"+tab,title)}${tag(good?yes:no,good?"":"attention")}</div>`;
  return "<h2>Диагностика</h2>"+panel(
    row("DayZ-Map.ru",state.account.user&&!state.account.connectionError,"Авторизован",state.account.connectionError||"Нет авторизации","account")+
    row("Локальный API",d.Port,d.ServiceStatus,"Нет подключения","marker-settings")+
    row("PrivateMarkers.json",d.FileWritable,"Доступен",d.FileError||"Проверьте путь","marker-settings")+
    row("Файлы OCR",u.ocr,"Установлены","Не хватает файлов","position-settings")+
    row("Помощник FPS",u.helper,state.performance?.HelperStatus||"Установлен","Файл не найден","performance")+
    row("Горячие клавиши",!Object.keys(state.hotkeyErrors||{}).length,"Нет ошибок","Ошибка регистрации","hotkeys")+
    row("Область GPS",p.HasRegion,"Настроена","Не задана","position-settings")+
    '<div class="cluster"><button class="action primary" data-ui="diagnose">Повторить проверку</button><button class="action" data-command="openRuntimeLog">Открыть журнал</button></div>');
}
function reveal(el){
  if(!el)return;
  for(let parent=el;parent;parent=parent.parentElement)if(parent.matches("details"))parent.open=true;
  el.scrollIntoView({block:"center"});el.classList.add("flash");
  setTimeout(()=>el.classList.remove("flash"),1800);
}
function searchable(root){
  return all("label,summary,h3,.key-row,.action",root).filter(el=>!el.closest(".actions [data-tab]")&&el.textContent.trim().length>2);
}
actions.search=()=>{
  const modal=document.createElement("dialog");
  document.body.append(modal);
  modal.innerHTML=`<div class="strip"><strong>Поиск по настройкам</strong>${btn("dismiss","Закрыть")}</div><input type="text" autofocus placeholder="Например, прозрачность"><section></section>`;
  const entries=[];
  const views={general:()=>renderGeneral()+preferencesPanel(),crosshair:renderCrosshair,tasks:renderBattlePass,performance:renderPerformance,monitor:renderMonitor,hotkeys:renderHotkeys,"position-settings":()=>renderPlayerPosition(true),"marker-settings":()=>renderDayZ(true),"performance-settings":renderPerformanceSettings,"task-settings":()=>renderBattlePass(true),"treasure-settings":()=>renderTreasures(true)};
  for(const [tab,title] of Object.entries(pageNames)){
    entries.push({tab,title});
    if(!views[tab])continue;
    const fragment=document.createElement("div");fragment.innerHTML=views[tab]();
    for(const field of searchable(fragment)){
      if(field.closest("[data-threshold-controls][hidden]"))continue;
      const label=field.cloneNode(true);all("option,button,kbd",label).forEach(n=>n.remove());
      const name=label.textContent.trim().replace(/\s+/g," ");
      const group=field.parentElement.closest("details")?.querySelector("summary")?.textContent.trim();
      if(name.length>2&&name.length<90)entries.push({tab,title:[title,group,name].filter(Boolean).join(" → "),name,group});
    }
  }
  const input=one("input",modal),results=one("section",modal);
  function filter(){
    const tokens=input.value.toLowerCase().trim().split(/\s+/);
    results.replaceChildren();
    for(const item of entries.filter(x=>tokens.every(t=>x.title.toLowerCase().includes(t))).slice(0,60)){
      const button=document.createElement("button");button.className="action";button.textContent=item.title;
      button.onclick=()=>{
        modal.close();actions.go(item.tab);
        if(item.name)reveal(searchable(one("#editor")).find(el=>el.textContent.replace(/\s+/g," ").includes(item.name)&&(!item.group||el.closest("details")?.querySelector("summary")?.textContent.trim()===item.group)));
      };
      results.append(button);
    }
    if(!results.children.length)results.textContent="Совпадений нет";
  }
  input.oninput=filter;input.onkeydown=e=>{if(e.key==="Enter")results.firstElementChild?.click()};
  actions.dismiss=()=>modal.close();
  modal.onclose=()=>{modal.remove();syncSessionMapPlacement()};
  filter();modal.showModal();syncSessionMapPlacement();
};
document.addEventListener("keydown",event=>{
  if(one(".hud-layout[open]")&&event.key!=="Escape")return;
  if(one("dialog[open]")){
    if(event.key==="Escape"){one("dialog[open]").close();event.preventDefault()}
    event.stopImmediatePropagation();return;
  }
  if(!event.ctrlKey||hotkeyCapture||!state)return;
  if(event.code==="KeyK"){event.preventDefault();event.stopImmediatePropagation();actions.search()}
  if(["crosshair","wheel"].includes(activeTab)&&["KeyZ","KeyY"].includes(event.code)&&!event.target.matches?.('input[type=text]')){
    event.preventDefault();event.stopImmediatePropagation();
    if(event.code==="KeyY"||event.shiftKey)actions.redo();else actions.undo();
  }
},true);
function showThumbnails(pictures){
  all("[data-profile-select]").forEach((el,i)=>{
    const svg=one("svg",el);
    if(!pictures[i]||!svg)return;
    const image=new Image(100,80);
    image.src=pictures[i];svg.replaceWith(image);
  });
}
function showOverlay(data){
  const area=one("#overlay");
  if(!area)return;
  const image=new Image();
  image.src=data;image.alt="Оверлей мониторинга";
  area.replaceChildren(image);
}
document.addEventListener("input",e=>{
  if(e.target.matches("[data-performance-color],[data-performance-number]")&&one("#overlay"))drawOverlay();
});


function showLayoutPreview(images){
  for(const [id,url] of Object.entries(images)){
    const img=one(`.hud-layout [data-piece="${id}"] img`);
    if(img)img.src=url;
  }
}
actions.layout=()=>{
  const modal=document.createElement("dialog");
  modal.className="hud-layout";
  modal.addEventListener("keydown",event=>event.stopPropagation());
  const config=state.config, wheel=config.Wheel, bp=state.battlePass.settings, fps=state.dayZ.settings.Performance;
  const monitors=state.monitors.filter(m=>m.Bounds?.Width&&m.Bounds.Height);
  monitors.sort((a,b)=>Number(b.Primary)-Number(a.Primary));
  const screens=[...(state.gameArea?[{DisplayName:"Окно DayZ",Bounds:state.gameArea}]:[]),...monitors];
  if(!screens.length)screens.push({DisplayName:"Экран",Bounds:{Width:screen.width,Height:screen.height}});
  const mapSettings=state.dayZ.settings.MapOverlay;
  const parts={
    map:{name:"Карта",x:mapSettings.Left,y:mapSettings.Top,w:mapSettings.Width,h:mapSettings.Height,minW:160,maxW:32768,minH:160,maxH:32768},
    aim:{name:"Прицел",x:config.AimOffsetX,y:config.AimOffsetY,size:config.AimScale,center:true,min:25,max:400},
    wheel:{name:"Колесо меток",x:wheel.OffsetX,y:wheel.OffsetY,size:wheel.Diameter,center:true,min:260,max:1000},
    tasks:{name:"Задания",x:bp.Left,y:bp.Top,w:bp.Width,h:bp.Height,minW:220,maxW:900,minH:92,maxH:850},
    fps:{name:"Мониторинг",x:fps.Left,y:fps.Top,w:fps.Width,h:fps.Height,minW:120,maxW:1200,minH:32,maxH:500}
  };
  let selected=({"task-settings":"tasks","performance-settings":"fps",wheel:"wheel"})[activeTab]||"aim";
  let surface=screens[0], drag=null;
  const initial=clone(parts), changed=new Set();
  modal.innerHTML=`<div class="strip"><h2>Расположение оверлеев</h2>
    <select aria-label="Область предпросмотра">${screens.map((m,i)=>`<option value="${i}">${esc(m.DisplayName)} · ${m.Bounds.Width} × ${m.Bounds.Height}</option>`).join("")}</select></div>
    <div class="hud-main"><div class="hud-viewport"><div class="hud-board" tabindex="0" aria-label="Расположение на экране">
    ${Object.entries(parts).map(([id,p])=>`<div data-piece="${id}" aria-label="${p.name}">
      ${id==="map"?`<div class="hud-tasks" style="opacity:${mapSettings.Opacity/100};display:grid;place-items:center">Карта</div>`:id==="tasks"?`<div class="hud-tasks"><b>Задания</b><div>${esc(state.battlePass.snapshot?.Tasks?.[0]?.Title||"Ежедневные задания")}</div><progress max="100" value="60"></progress></div>`:'<img draggable="false" alt="">'}
      ${["se","sw","ne","nw","e","w","n","s"].map(edge=>`<i data-edge="${edge}" style="cursor:${edge}-resize"></i>`).join("")}</div>`).join("")}</div></div>
    <aside><div class="hud-tabs">${Object.entries(parts).map(([id,p])=>`<div class="hud-layer"><input type="checkbox" checked data-show="${id}" title="Показать в макете" aria-label="${p.name} в макете"><button class="action" data-part="${id}">${p.name}</button></div>`).join("")}</div>
    <div class="hud-numbers"></div>
    <button class="action" data-center>По центру</button>
    <button class="action" data-restore>Вернуть исходное</button>
    <button class="action" data-layout-default>По умолчанию</button>
    <label class="cluster"><input type="checkbox" data-snap checked>Сетка 10 px</label>
    <div class="limit">Перетащите блок или потяните за любую сторону или угол. Стрелки сдвигают на 1 px, с Shift — на 10 px.</div></aside></div>
    <div class="strip"><span class="limit">Экран и видимость слоёв меняются только в предпросмотре.</span>
    <div class="cluster"><button class="action" data-cancel>Отмена</button><button class="action primary" data-apply>Применить</button></div></div>`;
  document.body.append(modal);
  const el=q=>one(q,modal), board=el(".hud-board"), viewport=el(".hud-viewport"), snap=el("[data-snap]");
  const clamp=(n,lo,hi)=>Math.max(lo,Math.min(hi,Math.round(n)));
  const diameter=()=>Math.min(540,Math.max(380,Math.floor(surface.Bounds.Height*.4)));
  function rect(id){
    const p=parts[id], {Width:W,Height:H}=surface.Bounds;
    const side=id==="aim"?Math.round(p.size*1.6):p.size||diameter();
    const w=Math.min(W,p.w||side),h=Math.min(H,p.h||side);
    return {w,h,x:p.center?Math.floor((W-w)/2)+p.x:p.x,y:p.center?Math.floor((H-h)/2)+p.y:p.y};
  }
  function limits(id){
    const p=parts[id], {Width:W,Height:H}=surface.Bounds,{w,h}=rect(id);
    const dx=Math.floor((W-w)/2),dy=Math.floor((H-h)/2);
    return p.center?{x:[-dx,W-w-dx],y:[-dy,H-h-dy],size:[p.min,id==="wheel"?Math.min(W,H,p.max):p.max]}:
      {x:[0,W-w],y:[0,H-h],w:[p.minW,Math.min(W,p.maxW)],h:[p.minH,Math.min(H,p.maxH)]};
  }
  function draw(){
    const {Width:W,Height:H}=surface.Bounds;
    const zoom=Math.min(viewport.clientWidth/W,viewport.clientHeight/H);
    board.style.width=W*zoom+"px";board.style.height=H*zoom+"px";
    board.style.setProperty("--grid",50*zoom+"px");board.classList.toggle("snap",snap.checked);
    for(const id of Object.keys(parts)){
      const r=rect(id),box=el(`[data-piece="${id}"]`);
      Object.assign(box.style,{left:clamp(r.x,0,W-r.w)*zoom+"px",top:clamp(r.y,0,H-r.h)*zoom+"px",width:r.w*zoom+"px",height:r.h*zoom+"px"});
      box.classList.toggle("picked",id===selected);
      el(`[data-part="${id}"]`).classList.toggle("chosen",id===selected);
    }
    const ranges=limits(selected);
    for(const input of all("[data-prop]",modal)){
      const k=input.dataset.prop;
      [input.min,input.max]=ranges[k];
      input.value=parts[selected][k]||(k==="size"?diameter():0);
    }
  }
  function select(id){
    selected=id;
    el(`[data-show="${id}"]`).checked=true;
    el(`[data-piece="${id}"]`).hidden=false;
    const labels={x:"X",y:"Y",size:id==="aim"?"Масштаб, %":"Диаметр, px",w:"Ширина",h:"Высота"};
    el(".hud-numbers").innerHTML=Object.keys(limits(id)).map(k=>`<label>${labels[k]}<input type="number" step="1" data-prop="${k}"></label>`).join("")+
      (parts[id].center?'<span class="limit">X и Y от центра экрана</span>':"")+
      (id==="wheel"?'<button class="action" data-auto>Авторазмер</button>':"");
    draw();
  }
  function constrain(id){
    const p=parts[id],ranges=limits(id);
    for(const k of ["w","h","size"])if(k in p && !(k==="size"&&id==="wheel"&&!p.size))p[k]=clamp(p[k],...ranges[k]);
    const next=limits(id);
    for(const k of ["x","y"])p[k]=clamp(p[k],...next[k]);
  }
  function move(values){
    Object.assign(parts[selected],values);
    if(selected==="wheel"&&"size" in values)parts.wheel.size=Math.max(260,values.size);
    constrain(selected);
    changed.add(selected);draw();
  }
  el("select").onchange=e=>{surface=screens[e.target.value];draw()};
  snap.onchange=draw;
  all("[data-show]",modal).forEach(check=>check.onchange=()=>{
    el(`[data-piece="${check.dataset.show}"]`).hidden=!check.checked;
    if(check.dataset.show===selected&&!check.checked){
      const other=one("[data-show]:checked",modal);
      if(other)select(other.dataset.show);
      else select(selected);
    }
  });
  el(".hud-numbers").onchange=e=>{
    const k=e.target.dataset.prop,p=parts[selected],b=surface.Bounds;
    if(!k)return;
    const max=k==="w"?b.Width-p.x:k==="h"?b.Height-p.y:Infinity;
    move({[k]:Math.min(max,e.target.valueAsNumber||0)});
  };
  el(".hud-numbers").onclick=e=>{if(e.target.hasAttribute("data-auto")){parts.wheel.size=0;move({})}};
  all("[data-part]",modal).forEach(button=>button.onclick=()=>select(button.dataset.part));
  el("[data-center]").onclick=()=>{
    const {w,h}=rect(selected),b=surface.Bounds;
    move(parts[selected].center?{x:0,y:0}:{x:(b.Width-w)/2,y:(b.Height-h)/2});
  };
  el("[data-restore]").onclick=()=>{parts[selected]=clone(initial[selected]);changed.delete(selected);draw()};
  el("[data-layout-default]").onclick=()=>{
    if(selected==="map")move({x:24,y:96,w:480,h:480});
    else if(selected==="tasks")move({x:24,y:160,w:360,h:470});
    else if(selected==="fps"){
      const {Left:x,Top:y,Width:w,Height:h}=state.performanceDefaults;
      move({x,y,w,h});
    }else{
      parts[selected].size=selected==="aim"?100:0;
      move({x:0,y:0});
    }
  };
  board.onpointerdown=e=>{
    const box=e.target.closest("[data-piece]");
    if(!box||e.button!==0)return;
    board.focus({preventScroll:true});select(box.dataset.piece);
    board.setPointerCapture(e.pointerId);
    const r=rect(selected), {Width:W,Height:H}=surface.Bounds;
    r.x=clamp(r.x,0,W-r.w);r.y=clamp(r.y,0,H-r.h);
    drag={x:e.clientX,y:e.clientY,start:clone(parts[selected]),edge:e.target.dataset.edge,r};
  };
  board.onpointermove=e=>{
    if(!drag)return;
    const zoom=board.getBoundingClientRect().width/surface.Bounds.Width;
    const dx=(e.clientX-drag.x)/zoom,dy=(e.clientY-drag.y)/zoom,p=drag.start;
    const round=n=>snap.checked&&!e.altKey?Math.round(n/10)*10:Math.round(n);
    const {edge,r}=drag,{Width:W,Height:H}=surface.Bounds;
    if(!edge){
      move({x:round((p.center?p.x:r.x)+dx),y:round((p.center?p.y:r.y)+dy)});
      return;
    }
    const sx=edge.includes("w")?-1:edge.includes("e")?1:0;
    const sy=edge.includes("n")?-1:edge.includes("s")?1:0;
    const maxW=sx<0?r.x+r.w:W-r.x,maxH=sy<0?r.y+r.h:H-r.y;
    if(!p.center){
      const w=sx?clamp(r.w+round(sx*dx),p.minW,Math.min(p.maxW,maxW)):r.w;
      const h=sy?clamp(r.h+round(sy*dy),p.minH,Math.min(p.maxH,maxH)):r.h;
      move({w,h,x:r.x+(sx<0?r.w-w:0),y:r.y+(sy<0?r.h-h:0)});
      return;
    }
    // A single edge scales squares around the midpoint of the opposite edge.
    const available=Math.min(sx?maxW:r.w+2*Math.min(r.x,W-r.x-r.w),sy?maxH:r.h+2*Math.min(r.y,H-r.y-r.h));
    const scale=selected==="aim"?1.6:1;
    const delta=Math.abs(sx*dx)>=Math.abs(sy*dy)?sx*dx:sy*dy;
    const size=clamp((r.w+round(delta))/scale,p.min,Math.min(p.max,Math.floor((available+.49)/scale)));
    const side=Math.round(size*scale);
    const anchor=(start,limit,dir)=>start+Math.floor((r.w-side)*(1-dir)/2)-Math.floor((limit-side)/2);
    move({size,x:anchor(r.x,W,sx),y:anchor(r.y,H,sy)});
  };
  board.onlostpointercapture=board.onpointercancel=board.onpointerup=()=>drag=null;
  modal.onkeydown=e=>{
    if(e.target.matches("input,select")||!e.key.startsWith("Arrow"))return;
    e.preventDefault();
    const k=["ArrowLeft","ArrowRight"].includes(e.key)?"x":"y";
    move({[k]:parts[selected][k]+(["ArrowLeft","ArrowUp"].includes(e.key)?-1:1)*(e.shiftKey?10:1)});
  };
  el("[data-cancel]").onclick=()=>modal.close();
  el("[data-apply]").onclick=()=>{
    for(const id of changed)constrain(id);
    const {aim,wheel,tasks,fps}=parts;
    modal.close();
    if(changed.has("aim")||changed.has("wheel"))update(c=>{
      if(changed.has("aim"))Object.assign(c,{AimOffsetX:aim.x,AimOffsetY:aim.y,AimScale:aim.size});
      if(changed.has("wheel"))Object.assign(c.Wheel,{OffsetX:wheel.x,OffsetY:wheel.y,Diameter:wheel.size});
    });
    const placement=p=>({Left:p.x,Top:p.y,Width:p.w,Height:p.h});
    if(changed.has("tasks"))updateBattlePass(s=>Object.assign(s,placement(tasks)));
    if(changed.has("fps")||changed.has("map"))updateDayZ(s=>{
      if(changed.has("fps"))Object.assign(s.Performance,placement(fps));
      if(changed.has("map"))Object.assign(s.MapOverlay,placement(parts.map));
    });
  };
  const observer=new ResizeObserver(draw);
  modal.onclose=()=>{observer.disconnect();modal.remove();syncSessionMapPlacement()};
  modal.showModal();syncSessionMapPlacement();select(selected);observer.observe(viewport);
  sendUi("layoutPreview");
};
