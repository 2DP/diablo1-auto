using System;
using System.Drawing;
using System.Windows.Forms;
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using System.Collections.Generic;
using System.Diagnostics;

public class Options {
 public string GameFile="";
 public bool Gold=true,Rare=true,Unique=true,Magic,Normal,SetGear,Crafted;
 public int Minimum=50,Range=1;
 public bool LeftSkill=true,RightSkill;
 public bool AutoHeal,AutoRefill;
 public int HealBelow=75;
 public bool ChaseFirst;
 public bool BreakBarrels=true,Explosive;
 public int ChaseLimit=6,SafeDistance=10,PickupRadius=3,NearCount=3,ScreenCount=6;
 public bool RightNear,RightScreen;
 public bool Door=true,Shelf=true,Explore=true,Detour=true,Sound=true;
 public bool[] Chest={true,true,true};
 public bool[] Potion={false,false,true,false,true,false,true};
 public bool BookOn=true,AllBooks=true,ScrollOn=true,AllScrolls;
 public bool[] Book=new bool[64],Scroll=new bool[64];
 public Options(){Scroll[11]=true;for(int i=0;i<Book.Length;i++)Book[i]=true;}
 public static string SettingsPath {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"BelzebubAutoHunt","settings.xml");}}
 public static Options Parse(Stream input){
  var o=(Options)new XmlSerializer(typeof(Options)).Deserialize(input);
  if(o.Minimum<1||o.Minimum>999999||o.Range<1||o.Range>12||o.Chest.Length!=3||o.Potion.Length!=7||o.Book.Length!=64||o.Scroll.Length!=64)throw new InvalidDataException();
  if(o.ChaseLimit<1||o.ChaseLimit>30)o.ChaseLimit=6;
  o.HealBelow=Math.Clamp(o.HealBelow,1,99999);
  o.SafeDistance=Math.Clamp(o.SafeDistance,2,30);o.PickupRadius=Math.Clamp(o.PickupRadius,1,8);
  o.NearCount=Math.Clamp(o.NearCount,1,8);o.ScreenCount=Math.Clamp(o.ScreenCount,1,100);
  return o;
 }
 public static Options Load(){
  try{if(File.Exists(SettingsPath))using(var s=File.OpenRead(SettingsPath))return Parse(s);}catch(Exception){MessageBox.Show("설정을 읽지 못해 기본값을 사용합니다.");}
  return new Options();
 }
 public void Save(){
  string path=SettingsPath;
  Directory.CreateDirectory(Path.GetDirectoryName(path));
  using(var file=File.Create(path+".new"))new XmlSerializer(typeof(Options)).Serialize(file,this);
  if(File.Exists(path))File.Replace(path+".new",path,null);else File.Move(path+".new",path);
 }
}

partial class Hunt {
 static string[] PotionNames={"힐링 포션","마나 포션","활력 포션","","풀 힐링 포션","풀 마나 포션","풀 활력 포션"};
 static readonly string[] Spells={"Frost Shard","Fire Bolt","Charged Bolt","Healing","Heal Other","Holy Bolt","Inferno","Warp","Firewall","Telekinesis","Lightning","Town Portal  ·  타운포탈","Flash","Circle of Ice","Phasing","Lightning Wall","Stone Curse","Fireball","Flame Wave","Chain Lightning","Ice Blast","","Mind Mace","Elemental","Golem","Frozen Orb","Meteor Cluster","Guardian","Nova","Sentinel","Teleport","Apocalypse","","Blizzard","Immolation","Dark Pact","","Insanity","","Bone Spirit","Blood Star","Sacrifice","Identify","Infravision","Resurrect"};
 class Dashboard:Form {
  static readonly Color ink=Color.FromArgb(25,39,52),muted=Color.FromArgb(78,95,110),green=Color.FromArgb(0,111,94),fog=Color.FromArgb(241,245,246),pale=Color.FromArgb(220,242,233);
  static float ScreenScale(){
   using(var g=Graphics.FromHwnd(IntPtr.Zero))return Math.Min(1.4f,g.DpiX/96f);
  }
  static readonly float scale=ScreenScale();
  static Font Face(float size,bool bold=false){return new Font("Malgun Gothic",size*scale,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);}
  readonly Dictionary<string,CheckBox> checks=new Dictionary<string,CheckBox>();
  readonly List<int> spells=new List<int>();
  readonly List<Button> tabs=new List<Button>();
  readonly List<Panel> pages=new List<Panel>();
  readonly List<CheckedListBox> lists=new List<CheckedListBox>();
  NumericUpDown amount,range,chase,safe,radius,near,screen,hpLimit;
  RadioButton frontFirst,chaseFirst;
  Label status,activity,saveStatus;
  Button save;
  TextBox gamePath;
  Label gameStatus;
  Button launch;
  bool loading,dirty;
  System.Windows.Forms.Timer pulse;
  static T Add<T>(Control parent,T c,int x,int y,int w,int h) where T:Control{
   c.SetBounds(x,y,w,h);parent.Controls.Add(c);return c;
  }
  static Label TextAt(Control p,string text,int x,int y,int w,int h,int size=14,bool bold=false,Color? color=null){
   return Add(p,new Label{Text=text,Font=Face(size,bold),ForeColor=color??ink,TextAlign=ContentAlignment.MiddleLeft,BackColor=Color.Transparent,AutoEllipsis=true},x,y,w,h);
  }
  static Button Btn(Control p,string s,int x,int y,int w,int h,Color bg,Color fg,Action click){
   var b=Add(p,new Button{Text=s,FlatStyle=FlatStyle.Flat,Font=Face(14,true),BackColor=bg,ForeColor=fg,Cursor=Cursors.Hand,UseVisualStyleBackColor=false},x,y,w,h);
   b.FlatAppearance.BorderSize=0;b.Click+=(sender,args)=>click();return b;
  }
  void Changed(){
   if(loading)return;
   dirty=true;saveStatus.Text="변경 사항이 있습니다. 적용 후 게임으로 돌아가세요.";saveStatus.ForeColor=muted;
  }
  CheckBox Box(Control p,string key,string text,int x,int y,int w=165){
   var b=Add(p,new CheckBox{Text=text,Font=Face(14),ForeColor=ink,Cursor=Cursors.Hand},x,y,w,30);
   checks.Add(key,b);b.CheckedChanged+=(s,e)=>{Changed();UpdateEnabled();};return b;
  }
  NumericUpDown Number(Control p,int x,int y,int max){
   var n=Add(p,new NumericUpDown{Minimum=1,Maximum=max,ThousandsSeparator=true,Font=Face(16,true),TextAlign=HorizontalAlignment.Right,BorderStyle=BorderStyle.FixedSingle},x,y,108,32);
   n.ValueChanged+=(s,e)=>Changed();return n;
  }
  Panel Page(string caption){
   int k=pages.Count;
   var b=Btn(this,caption,22+103*k,99,98,39,Color.White,muted,()=>ShowTab(k));tabs.Add(b);
   var page=Add(this,new Panel{BackColor=Color.White},22,148,714,344);pages.Add(page);return page;
  }
  public void ShowTab(int index){
   for(int i=0;i<pages.Count;i++){
    bool chosen=i==index;pages[i].Visible=chosen;
    tabs[i].BackColor=chosen?green:Color.White;tabs[i].ForeColor=chosen?Color.White:muted;
   }
  }
  void Title(Control p,string name,int y){
   TextAt(p,name,24,y,660,28,16,true,green);
  }
  void Rule(Control p,int y){Add(p,new Panel{BackColor=fog},24,y,666,2);}
  void SpellsPanel(Panel p,int i,string title,string key){
   int x=24+i*346;
   Box(p,key,title+" 줍기",x,12,152).Font=Face(16,true);
   Box(p,key+"All","모든 주문",x+180,12,130);
   var list=Add(p,new CheckedListBox{CheckOnClick=true,Font=Face(15),BorderStyle=BorderStyle.FixedSingle,ForeColor=ink,IntegralHeight=false},x,54,318,226);
   foreach(int j in spells)list.Items.Add(Spells[j]);
   list.ItemCheck+=(s,e)=>Changed();lists.Add(list);
   Btn(p,"전체 선택",x,292,105,34,fog,green,()=>SetSpells(i,true));
   Btn(p,"선택 해제",x+113,292,105,34,fog,muted,()=>SetSpells(i,false));
  }
  void SetSpells(int k,bool value){
   var key=k==0?"Scroll":"Book";checks[key].Checked=true;checks[key+"All"].Checked=false;
   for(int j=0;j<spells.Count;j++)lists[k].SetItemChecked(j,value);
  }
  void UpdateEnabled(){
   if(amount==null||lists.Count<2)return;
   if(near!=null&&screen!=null){
    near.Enabled=On("RightNear");screen.Enabled=On("RightScreen");
   }
   amount.Enabled=On("Gold");
   hpLimit.Enabled=On("AutoHeal");
   if(checks.ContainsKey("Explosive"))checks["Explosive"].Enabled=On("BreakBarrels");
   for(int i=0;i<2;i++){
    string key=i==0?"Scroll":"Book";
    checks[key+"All"].Enabled=On(key);
    lists[i].Enabled=On(key)&&!On(key+"All");
   }
  }
  bool On(string key){return checks[key].Checked;}
  public void Fill(Options o){
   loading=true;
   foreach(var entry in checks){
    string key=entry.Key;
    if(key.StartsWith("Potion"))entry.Value.Checked=o.Potion[int.Parse(key.Substring(6))];
    else if(key.StartsWith("Chest"))entry.Value.Checked=o.Chest[int.Parse(key.Substring(5))];
    else if(key=="Book"||key=="Scroll")entry.Value.Checked=key=="Book"?o.BookOn:o.ScrollOn;
    else if(key=="BookAll"||key=="ScrollAll")entry.Value.Checked=key=="BookAll"?o.AllBooks:o.AllScrolls;
    else entry.Value.Checked=(bool)typeof(Options).GetField(key).GetValue(o);
   }
   near.Value=o.NearCount;screen.Value=o.ScreenCount;safe.Value=o.SafeDistance;radius.Value=o.PickupRadius;
   amount.Value=o.Minimum;range.Value=o.Range;chase.Value=o.ChaseLimit;
   hpLimit.Value=o.HealBelow;
   frontFirst.Checked=!o.ChaseFirst;chaseFirst.Checked=o.ChaseFirst;
   for(int j=0;j<spells.Count;j++){
    lists[0].SetItemChecked(j,o.Scroll[spells[j]]);lists[1].SetItemChecked(j,o.Book[spells[j]]);
   }
   loading=false;UpdateEnabled();
  }
  public Options Values(){
   var o=new Options{Minimum=(int)amount.Value,Range=(int)range.Value,BookOn=On("Book"),AllBooks=On("BookAll"),ScrollOn=On("Scroll"),AllScrolls=On("ScrollAll")};
   o.GameFile=gamePath.Text;
   o.NearCount=(int)near.Value;o.ScreenCount=(int)screen.Value;o.SafeDistance=(int)safe.Value;o.PickupRadius=(int)radius.Value;
   o.ChaseLimit=(int)chase.Value;
   o.HealBelow=(int)hpLimit.Value;
   o.ChaseFirst=chaseFirst.Checked;
   foreach(var pair in checks){
    string key=pair.Key;
    if(key.StartsWith("Potion"))o.Potion[int.Parse(key.Substring(6))]=On(key);
    else if(key.StartsWith("Chest"))o.Chest[int.Parse(key.Substring(5))]=On(key);
    else if(!key.StartsWith("Book")&&!key.StartsWith("Scroll"))typeof(Options).GetField(key).SetValue(o,On(key));
   }
   for(int j=0;j<spells.Count;j++){
    o.Scroll[spells[j]]=lists[0].GetItemChecked(j);o.Book[spells[j]]=lists[1].GetItemChecked(j);
   }
   return o;
  }
  void GameInfo(){
   bool valid=Available(gamePath.Text);
   launch.Enabled=valid;
   gameStatus.Text=valid?"실행 파일을 확인했습니다.":"Belzebub.exe 또는 Belzebub-ChainFix.exe를 선택하세요.";
   gameStatus.ForeColor=valid?green:Color.FromArgb(158,79,25);
  }
  void Browse(){
   using(var dlg=new OpenFileDialog()){
    dlg.Title="디아블로 1 벨제붑 실행 파일 선택";
    dlg.Filter="벨제붑 실행 파일|Belzebub.exe;Belzebub-ChainFix.exe|실행 파일 (*.exe)|*.exe";
    dlg.RestoreDirectory=true;
    if(File.Exists(gamePath.Text))dlg.InitialDirectory=Path.GetDirectoryName(gamePath.Text);
    if(dlg.ShowDialog(this)!=DialogResult.OK)return;
    if(!Available(dlg.FileName)){
     MessageBox.Show(this,"지원하는 벨제붑 1.045 실행 파일이 아닙니다. 기존 경로를 유지합니다.","게임 위치 확인");return;
    }
    gamePath.Text=dlg.FileName;GameInfo();Changed();
   }
  }
  void LaunchGame(){
   try{
    if(dirty&&!Apply())return;
    string file=prefs.GameFile;
    if(!Available(file)){GameInfo();return;}
    foreach(string name in new[]{"Belzebub","Belzebub-ChainFix"})
     foreach(var p in Process.GetProcessesByName(name))using(p){
      if(SameInstall(p.MainModule.FileName,file)){note="게임이 이미 실행 중입니다. 게임 창을 선택하세요.";return;}
     }
    using(var started=Process.Start(new ProcessStartInfo(file){WorkingDirectory=Path.GetDirectoryName(file),UseShellExecute=false})){
     note="게임을 실행했습니다. 던전에서 X를 누르세요.";
    }
   }catch(Exception ex){MessageBox.Show(this,ex.Message,"게임 실행 실패");}
  }
  bool Apply(){
   try{
    if(gamePath.Text.Length>0&&!Available(gamePath.Text)){
     ShowTab(4);GameInfo();MessageBox.Show(this,"게임 실행 파일을 다시 선택하세요.","게임 위치 확인");return false;
    }
    var next=Values();next.Save();prefs=next;dirty=false;
    if(next.GameFile.Length>0)note="던전에서 X를 눌러 시작하세요.";
    saveStatus.Text="설정을 저장하고 적용했습니다.";saveStatus.ForeColor=green;
    return true;
   }catch(Exception ex){MessageBox.Show(ex.Message,"설정을 저장할 수 없습니다");return false;}
  }
  public Dashboard(){
   loading=true;
   SuspendLayout();
   AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
   Text="벨제붑 자동사냥";Font=Face(14);BackColor=fog;ForeColor=ink;ClientSize=new Size(758,602);
   FormBorderStyle=FormBorderStyle.FixedSingle;MaximizeBox=false;StartPosition=FormStartPosition.CenterScreen;
   var head=Add(this,new Panel{BackColor=ink},0,0,758,84);
   TextAt(head,"벨제붑 자동사냥",24,9,330,36,23,true,Color.White);
   activity=TextAt(head,note,25,45,580,28,14,false,Color.FromArgb(197,215,221));
   status=TextAt(head,"●   대기 중",620,24,112,36,15,true,green);
   status.BackColor=pale;status.TextAlign=ContentAlignment.MiddleCenter;
   var p=Page("골드 · 장비");Title(p,"골드",16);
   Box(p,"Gold","골드 줍기",26,54);amount=Number(p,199,55,999999);
   TextAt(p,"골드 이상인 무더기만 줍습니다.",322,51,351,34,14,false,muted);
   Rule(p,105);Title(p,"장비 등급",118);
   string[] grades={"Normal","Magic","Rare","Unique","SetGear","Crafted"};
   string[] captions={"일반","매직","레어","유니크","세트","제작"};
   for(int i=0;i<grades.Length;i++)Box(p,grades[i],captions[i],26+(i%3)*221,158+(i/3)*44);
   Rule(p,253);
   TextAt(p,"처리 순서",24,269,100,26,14,true,green);
   TextAt(p,"위협이 가까우면 전투 우선 · 안전하면 주변 수집",132,269,545,26,15,true);
   TextAt(p,"수집 거리와 오른쪽 스킬 사용 조건은 [상황 설정]에서 변경하세요.",24,298,670,30,14,false,muted);
   p=Page("포션");Title(p,"바닥에서 주울 포션",10);
   for(int k=0;k<3;k++)Box(p,"Potion"+k,PotionNames[k],26+220*k,47);
   for(int k=4;k<=6;k++)Box(p,"Potion"+k,PotionNames[k],26+220*(k-4),84);
   Rule(p,125);Title(p,"자동사냥 중 회복",136);
   Box(p,"AutoHeal","자동 사용",26,178);
   TextAt(p,"HP",202,176,38,32,15,true);hpLimit=Number(p,244,178,99999);
   TextAt(p,"미만일 때 벨트 포션 사용",366,176,310,32,15,false);
   Box(p,"AutoRefill","벨트 회복 포션이 1/3 이하일 때 빈칸 한 번에 채우기",26,218,660);
   TextAt(p,"사용 · 보충 순서    풀 힐링 → 힐링 → 활력 → 풀 활력",24,264,668,28,14,true,green);
   TextAt(p,"줍기 설정과 별개로 작동합니다. 보충할 때 인벤토리가 잠시 열립니다.",24,295,668,29,14,false,muted);
   p=Page("스크롤·책");
   spells.Add(11);
   for(int k=0;k<Spells.Length;k++)if(k!=11&&Spells[k]!="")spells.Add(k);
   SpellsPanel(p,0,"스크롤","Scroll");SpellsPanel(p,1,"마법책","Book");
   p=Page("사냥 · 탐색");Title(p,"열기",12);
   Box(p,"Door","닫힌 문",26,47);Box(p,"Shelf","책장 · 책꽂이",246,47);
   string[] chests={"작은 상자","중간 상자","큰 상자"};
   for(int k=0;k<3;k++)Box(p,"Chest"+k,chests[k],26+220*k,83);
   Rule(p,128);Title(p,"이동과 전투",138);
   Box(p,"Explore","미방문 구역 탐색",26,174,205);Box(p,"Detour","벽 우회",246,174);
   Box(p,"Sound","시작 · 정지 차임음",466,174,200);
   TextAt(p,"공격 거리",26,220,115,32,14,true);range=Number(p,147,222,12);
   TextAt(p,"칸    근접 공격은 1칸, 원거리 공격은 사거리에 맞추세요.",266,216,440,40,13,false,muted);
   Rule(p,261);
   TextAt(p,"공격 슬롯",26,269,115,30,14,true);
   Box(p,"LeftSkill","왼쪽 스킬",147,269,155);
   Box(p,"RightSkill","오른쪽 스킬",326,269,165);
   TextAt(p,"두 슬롯을 켜면 조건을 만족할 때 번갈아 사용합니다. 모두 끄면 기본 공격을 합니다.",24,304,674,28,13,false,muted);
   p=Page("게임 위치");Title(p,"디아블로 1 벨제붑 실행 파일",20);
   gamePath=Add(p,new TextBox{ReadOnly=true,BackColor=fog,ForeColor=ink,Font=Face(15),Text=prefs.GameFile,BorderStyle=BorderStyle.FixedSingle},24,66,532,35);
   Btn(p,"찾아보기",570,59,120,38,fog,green,Browse);
   gameStatus=TextAt(p,"",24,105,665,34,14,true);
   Rule(p,154);
   TextAt(p,"처음 한 번만 설정하세요",24,170,650,30,16,true,green);
   TextAt(p,"실행 파일을 선택하고 저장 및 적용을 누르세요. 앱을 옮겨도 이 PC의 위치를 기억합니다.",24,204,660,34,14,false,muted);
   TextAt(p,"다른 PC에서는 그곳에 설치한 게임을 선택하세요. 게임 파일은 포함되지 않습니다.",24,237,660,32,14,false,muted);
   launch=Btn(p,"게임 실행",24,284,135,40,green,Color.White,LaunchGame);
   GameInfo();
   p=Page("전투 전략");Title(p,"공격 우선순위",8);
   frontFirst=Add(p,new RadioButton{Text="바로 앞 몬스터 우선",Font=Face(14,true)},26,40,250,30);
   chaseFirst=Add(p,new RadioButton{Text="추격 우선",Font=Face(14,true)},354,40,250,30);
   chaseFirst.CheckedChanged+=(s,e)=>Changed();
   TextAt(p,"추격 우선은 다른 몬스터가 다가와도 현재 목표를 유지합니다. 계단은 자동으로 이용하지 않습니다.",24,72,675,26,13,false,muted);
   Rule(p,105);
   TextAt(p,"최대 추격 거리",26,116,125,32,14,true);chase=Number(p,156,117,30);
   TextAt(p,"칸    거리를 좁히지 못하면 6초 동안 다른 목표를 찾습니다.",274,113,421,40,13,false,muted);
   TextAt(p,"몬스터가 몰려도 자동으로 물러나지 않습니다.",26,159,660,30,14,false,muted);
   Rule(p,202);Title(p,"길을 막는 배럴",212);
   Box(p,"BreakBarrels","우회로가 없을 때만 파괴",26,248,291);
   Box(p,"Explosive","폭발 배럴도 포함",354,248,280);
   TextAt(p,"폭발 배럴은 주변에 피해를 줄 수 있습니다. 기본 설정에서는 건너뜁니다.",24,290,670,28,13,false,muted);
   p=Page("상황 설정");Title(p,"주변 수집 우선",8);
   TextAt(p,"가장 가까운 적이",24,43,135,30,14,true);safe=Number(p,164,43,30);safe.Minimum=2;
   TextAt(p,"칸 밖이면",282,43,90,30);radius=Number(p,382,43,8);
   TextAt(p,"칸 이내의 상자와 아이템 먼저",500,43,210,30,13);
   TextAt(p,"벽과 장애물을 우회하는 거리로 계산합니다. 피해 감지 시 3초간 전투를 우선합니다.",24,83,670,30,13,false,muted);
   Rule(p,120);Title(p,"오른쪽 스킬 사용 조건",130);
   Box(p,"RightNear","바로 옆 몬스터",26,169,176);near=Number(p,211,169,8);
   TextAt(p,"마리 이상",331,169,350,30);
   Box(p,"RightScreen","화면 안의 몬스터",26,213,176);screen=Number(p,211,213,100);
   TextAt(p,"마리 이상",331,213,350,30);
   TextAt(p,"[사냥 · 탐색]에서 오른쪽 스킬을 켜세요. 체크한 조건 중 하나만 맞아도 사용합니다.",24,260,676,30,13,false,muted);
   TextAt(p,"조건을 모두 해제하면 제한 없이 사용합니다. 조건 미달 시 왼쪽 또는 기본 공격을 합니다.",24,290,676,30,13,false,muted);
   TextAt(this,"게임에서  X  시작 / 정지       Esc  정지       End  앱 종료",24,498,690,36,14,true);
   saveStatus=TextAt(this,"적용한 설정은 다음 실행에도 유지됩니다.",24,540,410,40,13,false,muted);
   Btn(this,"기본값 복원",453,539,122,42,Color.White,ink,()=>{Fill(new Options());Changed();});
   save=Btn(this,"저장 및 적용",587,539,149,42,green,Color.White,()=>Apply());
   Fill(prefs);ShowTab(launch.Enabled?0:4);
   pulse=new System.Windows.Forms.Timer{Interval=200};
   pulse.Tick+=(s,e)=>{
    if(quit){Close();return;}
    activity.Text=note;status.Text=active?"●   사냥 중":"●   대기 중";
    status.BackColor=active?Color.FromArgb(86,226,177):pale;save.Enabled=!active;
   };
   pulse.Start();
   FormClosing+=(s,e)=>{
    if(!quit&&dirty&&MessageBox.Show("적용하지 않은 변경 사항을 버리고 종료할까요?","벨제붑 자동사냥",MessageBoxButtons.YesNo)!=DialogResult.Yes){e.Cancel=true;return;}
    pulse.Stop();quit=true;
   };
   FormClosed+=(s,e)=>pulse.Dispose();
   ResumeLayout(true);
  }
 }
 static void SettingsTest(){
  var o=new Options{Minimum=250,Door=false,AllBooks=false,Range=7,LeftSkill=false,RightSkill=true,GameFile=@"D:\게임 폴더\Belzebub.exe"};
  o.AutoHeal=o.AutoRefill=true;o.HealBelow=103;
  o.Potion[1]=true;o.Book[10]=true;o.Book[11]=false;o.Chest[1]=false;
  o.RightNear=true;o.NearCount=4;o.ChaseLimit=9;o.Explosive=true;o.ChaseFirst=true;
  using(var stream=new MemoryStream()){
   new XmlSerializer(typeof(Options)).Serialize(stream,o);stream.Position=0;
   prefs=Options.Parse(stream);
   Valid(prefs.AutoHeal&&prefs.AutoRefill&&prefs.HealBelow==103);
   Valid(prefs.GameFile==o.GameFile&&SameInstall(@"d:\게임 폴더\Belzebub-ChainFix.exe",prefs.GameFile));
   Valid(!SameInstall(@"D:\다른 폴더\Belzebub.exe",prefs.GameFile)&&!SameInstall(o.GameFile,""));
   Valid(prefs.Range==7&&Loot(0x636a70,25,249)==null&&Loot(0x636a70,25,250)!=null);
   Valid(!prefs.LeftSkill&&prefs.RightSkill&&prefs.ChaseFirst);
   Valid(prefs.RightNear&&prefs.NearCount==4&&prefs.ChaseLimit==9&&prefs.Explosive&&Openable(0x643e20,5,0)=="배럴");
   Valid(Loot(0x636f00,1,0)!=null&&Loot(0x636710,34,10)!=null&&Loot(0x636710,34,11)==null);
   Valid(Openable(0x644540,34,1)==null&&Openable(0x644348,19,0)==null);
  }
  prefs=new Options();
  foreach(int type in new[]{0,4,5,7}){
   var record=ActionData(new Target{type=type,id=1245,x=28,y=34},2,512);
   Valid(record.Length==56&&I(record,0)==type&&I(record,16)==(28|(34<<16)));
   Valid(I(record,20)==(type==0?1:type==7?4:2)&&I(record,28)==(type==7?31:0));
  }
  var header=new byte[16];header[2]=1;header[4]=8;
  Valid(IsVacant(header));header[12]=1;Valid(!IsVacant(header));
  Console.WriteLine("Settings, action records and occupied-queue checks passed.");
 }
 static void Preview(){
  using(var form=new Dashboard()){
   form.Show();Application.DoEvents();
   for(int i=0;i<7;i++){
    form.ShowTab(i);Application.DoEvents();
    using(var bmp=new Bitmap(form.Width,form.Height)){
     form.DrawToBitmap(bmp,new Rectangle(0,0,bmp.Width,bmp.Height));bmp.Save("preview"+i+".png");
    }
   }
   Valid(!form.Values().ChaseFirst);
   form.Fill(new Options{Minimum=376,Door=false,Sound=false,LeftSkill=false,RightSkill=true,RightScreen=true,ScreenCount=9,ChaseLimit=12,BreakBarrels=false,ChaseFirst=true});
   Valid(form.Values().ChaseFirst);
   Valid(!form.Values().AutoHeal&&!form.Values().AutoRefill&&form.Values().HealBelow==75);
   Valid(form.Values().RightScreen&&form.Values().ScreenCount==9&&form.Values().ChaseLimit==12&&!form.Values().BreakBarrels);
   Valid(form.Values().Minimum==376&&!form.Values().Door&&!form.Values().Sound);
   Valid(!form.Values().LeftSkill&&form.Values().RightSkill);
   form.Fill(new Options{AutoHeal=true,AutoRefill=true,HealBelow=90});
   Valid(form.Values().AutoHeal&&form.Values().AutoRefill&&form.Values().HealBelow==90);
  }
 }
}
