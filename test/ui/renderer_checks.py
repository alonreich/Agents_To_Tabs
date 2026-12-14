from playwright.sync_api import sync_playwright
import pathlib,json,sys
out=pathlib.Path(sys.argv[1]);out.mkdir(exist_ok=True,parents=True)
root=pathlib.Path("src/AgentsToTabs.App/wwwroot").resolve()
for name in ["app","diff"]:
 if not (root/(name+".js.map")).is_file():continue
 m=json.loads((root/(name+".js.map")).read_text(encoding="utf8"))
 print('map comparison',[(s,(root/s).read_text(encoding='utf8')==c.replace('\r\n','\n')) for s,c in zip(m['sources'],m['sourcesContent']) if 'web/src' in s and (root/s).is_file()])
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",headless=True)
 page=b.new_page(viewport={"width":1200,"height":800})
 page.on("pageerror", lambda x:print('ERR',x))
 page.on('console',lambda m:print(m.type,m.text[:200]) if m.type=="error" else None)
 page.route("**/*",lambda r:r.continue_() if r.request.url.startswith("file:") else r.abort())
 page.add_init_script("""(()=>{
const t={viewId:'v1',missionId:'m1',number:1,label:'Shop',fullPath:'D:/Work/Shop',projectId:'pr',title:'Fix the checkout button',role:'Controller',runId:'r',leaseGen:1,runState:'Busy',state:'Working',mode:'Project',priority:'Normal',hooks:true,holds:[{kind:'usage-week',text:'Paused at the weekly usage threshold'}],queue:[],recent:[],waitFor:[],status:'Open',peers:[],suggestions:[],grants:[],transferState:'None',autoResumeOnReset:true,editorHeight:180};
window.SX={activeAccountId:'a',activeViewId:'v1',settings:{theme:'dark',wordWrap:true,editorFontSize:14},accounts:[{id:'a',kind:'Subscription',alias:'Personal',email:'sample@example.org',color:'#34a2ef'}],usage:{kind:'subscription',weeklyPct:98,observedAt:new Date().toISOString(),fiveHourPct:90,affected:2,needsDecision:[{kind:'week',triggerPct:98}]},cards:[{id:'c',type:'warning',toMissionId:'m1',fromMissionId:'m2',fromTitle:'Test payments',toTitle:t.title,from:2,to:1,text:'Check before editing.'}],tabs:[t,{...t,number:2,runId:'r2',missionId:'m2',viewId:'v2',title:'Test payments'}],others:[],notices:[],claude:{path:'test',capabilities:[]}};
window.sent=[];window.chrome=window.chrome||{};window.chrome.webview={addEventListener:(evt,f)=>window.recv=f,postMessage:m=>{window.sent.push(m.name);let data=m.name==='state'?SX:m.name==='finder.search'?{results:[],unverified:0}:m.name==='drafts'?[{id:'d'+m.args.missionId,kind:'main',revision:1,savedRevision:1,text:'',caret:0,scroll:0}]:m.name==='snapshot'?{data:'',seq:0}:m.name==='changes'?Array.from({length:401},(_,i)=>({id:401-i,path:'test'+(401-i)+'.txt',at:'2026-12-14T12:30:00Z',kind:'modify',attribution:'confirmed',added:1,removed:0})):[];if(m.id)queueMicrotask(()=>window.recv({data:{t:'res',id:m.id,ok:true,data}}))}};
window.tick=()=>window.recv({data:{t:'state',data:SX}})})();""")
 page.goto((root/"index.html").as_uri())
 page.locator(".card textarea:visible").first.wait_for()
 page.locator(".change:visible").first.wait_for()
 results=[]
 def check(name,wanted,observed):
  results.append({"check":name,"wanted":wanted,"actual":observed,"passed":observed==wanted})
 check("16 Weekly label",True,"weekly" in page.locator(".usage-decision strong").inner_text().lower())
 check("39 Latest of 401 files accessible",True,"test401.txt" in page.locator(".change:visible .c-path").all_text_contents())
 page.locator(".card textarea:visible").first.fill("My edited note")
 page.locator(".usage-decision input").uncheck()
 page.evaluate("tick()")
 check("41 Preserve edited note on unrelated refresh","My edited note",page.locator(".card textarea:visible").first.input_value())
 check("41 Preserve checkbox on unrelated refresh",False,page.locator(".usage-decision input").is_checked())
 for w,h in [(1200,800),(800,580),(560,420),(560,420)]:
  page.set_viewport_size({"width":w,"height":h})
  page.evaluate("()=> new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(()=>r(1))))")
  marker="with note" if page.evaluate("SX.cards.length") else "no note or warning"
  pos=page.locator(".ed-foot button:visible").first.bounding_box()
  bottom=round(pos["y"]+pos["height"])
  check(f"42 Send button fully in view at {w}x{h} {marker} (bottom {bottom})",True,bottom<=h)
  if marker=="with note":page.screenshot(path=out/("review-"+str(w)+".png"))
  if w==560: page.evaluate("SX.cards=[]; SX.usage.needsDecision=[]; SX.tabs.forEach(t=>t.holds=[]); tick()")
 page.set_viewport_size({"width":1200,"height":800})
 page.evaluate("SX.activeViewId='v2'; tick()")
 check("21 Adopt explicit host selection","2",page.locator('.tab.active .t-num').inner_text())
 page.keyboard.press("Control+t")
 page.locator('[role=dialog]').first.wait_for()
 before=page.locator('.tab.active .t-num').inner_text()
 page.keyboard.press("Control+Tab")
 check("43 No tab change behind Sessions",before,page.locator('.tab.active .t-num').inner_text())
 b.close()
 (out/"ui-results.json").write_text(json.dumps(results,indent=2),encoding="utf8")
 for result in results:print("PASS" if result["passed"] else "FAIL",result["check"],"actual",result["actual"])
 sys.exit(1 if any(not x["passed"] for x in results) else 0)
