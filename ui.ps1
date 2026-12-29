$ErrorActionPreference='Continue'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Windows.Forms,System.Drawing
Add-Type @'
using System;using System.Diagnostics;using System.Runtime.InteropServices;
public static class N{[DllImport("user32.dll")]static extern IntPtr SendMessageTimeout(IntPtr h,uint m,IntPtr w,IntPtr l,uint f,uint t,out IntPtr r);
public static string Freeze(IntPtr h,int ms){var all=Stopwatch.StartNew();double max=0,sum=0,last=0;while(all.ElapsedMilliseconds<ms){var s=Stopwatch.StartNew();IntPtr r;SendMessageTimeout(h,0,IntPtr.Zero,IntPtr.Zero,0,30000,out r);double d=s.Elapsed.TotalMilliseconds;if(d>max)max=d;if(d>16){sum+=d;last=all.ElapsedMilliseconds;}System.Threading.Thread.Sleep(1);}return string.Format("longest freeze {0:0} ms, total {1:0} ms, settled at {2:0} ms",max,sum,last);}}
'@
$ff="$PWD\new\FightClip_GitHub\FFmpeg\ffmpeg.exe"; $v="$env:TEMP\v"; mkdir $v -Force|Out-Null
& $ff -y -loglevel error -f lavfi -i "testsrc2=s=320x180:r=30:d=1" -pix_fmt yuv420p "$v\a.mp4"
& $ff -y -loglevel error -f lavfi -i "testsrc2=s=320x180" -frames:v 1 "$v\a.jpg"
$d="$env:LOCALAPPDATA\FightClip"
$out="$PWD\shots"; mkdir $out -Force|Out-Null
$root=[Windows.Automation.AutomationElement]::RootElement; $AE=[Windows.Automation.AutomationElement]
function Find($p,$val){$root.FindFirst('Descendants',(New-Object Windows.Automation.AndCondition((New-Object Windows.Automation.PropertyCondition($AE::ProcessIdProperty,$app.Id)),(New-Object Windows.Automation.PropertyCondition($p,$val)))))}
function Combo($id){(Find $AE::AutomationIdProperty $id).GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()|%{$_.Current.Name}}
function Shot($n){$b=[Windows.Forms.Screen]::PrimaryScreen.Bounds;$m=New-Object Drawing.Bitmap $b.Width,$b.Height;$g=[Drawing.Graphics]::FromImage($m);$g.CopyFromScreen(0,0,0,0,$b.Size);$m.Save("$out\$n.jpg",[Drawing.Imaging.ImageFormat]::Jpeg)}
function Start-App($which){$script:app=Start-Process "$PWD\$which\FightClip_GitHub\publish\win-x64\FightClip.exe" -PassThru; Start-Sleep 15; $app.Refresh(); $script:h=$app.MainWindowHandle}
foreach($count in 300,1000){
 Remove-Item $d -Recurse -Force -EA 0; mkdir $d|Out-Null; $c=[guid]::NewGuid(); $e=[guid]::NewGuid()
 1..$count|%{Copy-Item "$v\a.mp4" "$v\m$_.mp4";Copy-Item "$v\a.jpg" "$v\m$_.jpg"}
 @(1..$count|%{@{Id=[guid]::NewGuid();FilePath="$v\m$_.mp4";ThumbnailPath="$v\m$_.jpg";DisplayTitle="Match $_";ComboRecipe="2MK > 236HP > 623HP > 214214K";StartCondition="Counter hit";Damage="$_";Notes="memo";Tags=@("corner");CategoryId=$c}})|ConvertTo-Json -Depth 5|Set-Content "$d\videos.json" -Encoding utf8
 ConvertTo-Json -Depth 6 -InputObject @(@{Id=$c;Name="Big";Children=@()},@{Id=$e;Name="Empty";Children=@()})|Set-Content "$d\categories.json" -Encoding utf8
 foreach($w in 'old','new'){
  Start-App $w
  "== $w, $count videos"
  (Find $AE::NameProperty 'Empty')|Out-Null
  $tree=(Find $AE::AutomationIdProperty 'CategoryTree').FindAll('Children',[Windows.Automation.Condition]::TrueCondition)
  $si=[Windows.Automation.SelectionItemPattern]::Pattern
  $tree[1].GetCurrentPattern($si).Select(); Start-Sleep 3
  $tree[0].GetCurrentPattern($si).Select(); "open category: "+[N]::Freeze($h,9000)
  foreach($id in 'ShowTitleCheck','ShowRecipeCheck','ShowDamageCheck'){ (Find $AE::AutomationIdProperty $id).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle(); "toggle ${id}: "+[N]::Freeze($h,6000)}
  if($w -eq 'new'){Shot "list$count"}
  Stop-Process $app.Id; Start-Sleep 2
 }}
"== remember sort and filter"
Start-App 'new'; "at start: $(Combo 'SortComboBox') / $(Combo 'FilterComboBox')"
foreach($x in @('SortComboBox',2),@('FilterComboBox',2)){$b=Find $AE::AutomationIdProperty $x[0];$b.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand();Start-Sleep 1;$b.FindAll('Descendants',(New-Object Windows.Automation.PropertyCondition($AE::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem)))[$x[1]].GetCurrentPattern($si).Select();$b.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse();Start-Sleep 1}
"changed to: $(Combo 'SortComboBox') / $(Combo 'FilterComboBox')"
[void]$app.CloseMainWindow(); Start-Sleep 3
Start-App 'new'; "after restart: $(Combo 'SortComboBox') / $(Combo 'FilterComboBox')"; Shot 'restart'
Stop-Process $app.Id
$log="$([Environment]::GetFolderPath('Desktop'))\FightClip_error.txt"; if(Test-Path $log){"ERROR LOG";Get-Content $log|select -First 30}
Get-ChildItem $out\*.jpg|%{$t=[Convert]::ToBase64String([IO.File]::ReadAllBytes($_.FullName));$n=$_.BaseName;for($i=0;$i -lt $t.Length;$i+=4000){"IMG $n "+$t.Substring($i,[Math]::Min(4000,$t.Length-$i))}}
exit 0
