$ErrorActionPreference='Stop'
Add-Type -Path "$PSScriptRoot/AnimalOrder.cs"
$root=New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot ('test-'+[guid]::NewGuid().ToString('N')))
$prices=[long[]]@(1,2,2,2,2,12,14,16,18,2,3,3,2,3,12,14,16,18,4,4,2,3,4,12,14,16,18,4,2,3,4,4,12,14,16,18,10,12,14,16,18,20,22,24,26,14,16,18,20,22,24,26,28,30,18,20,22,24,26,28,30,32,34,22,24,26,28,30,32,34,36,38,26,28,30,32,34,36,38,40,100)
$plan=[AnimalPriorityOnce.Plan]::Build($prices)
if (![AnimalPriorityOnce.Plan]::Matches(@('order-once-slot=0'),0,'') -or
    [AnimalPriorityOnce.Plan]::Matches(@('order-once-slot=0'),1,'') -or
    [AnimalPriorityOnce.Plan]::Matches(@(''),0,'')){throw 'slot selection'}
if ($plan.Count -ne 81 -or ($plan[0..23] -join ',') -ne '0,1,2,11,9,12,4,13,3,10,20,29,28,21,27,19,30,18,22,31,36,46,47,37'){throw 'priority'}
for ($i=25;$i -lt 81;$i++){if($prices[$plan[$i]] -lt $prices[$plan[$i-1]]){throw 'cost sort'}}
foreach($n in 4,8,20,81){$sum=($prices[$plan[0..($n-1)]]|Measure-Object -Sum).Sum; "$n animals = $sum AP"}
$ticket=[string[]]@('RI-zoo-v1','0',[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes('RI-zoo-once|owner'))),'initial')
if (![AnimalPriorityOnce.Plan]::Matches($ticket,0,'owner') -or [AnimalPriorityOnce.Plan]::Matches($ticket,0,'different') -or [AnimalPriorityOnce.Plan]::Matches($ticket,1,'owner')){throw 'identity'}
$start=[int[]](80..0)
$read=[Func[int[]]]{return ,$script:board.Clone()}
$write=[Action[int,int]]{param($i,$id) $script:board[$i]=$id}
foreach($mode in 'apply','throw','ignore','bad'){
 $dir=New-Item -ItemType Directory -Path (Join-Path $root $mode)
 $ticket|Set-Content -LiteralPath "$dir/priority.pending"
 $script:board=$start.Clone()
 $script:once=$true
 $writer=[Action[int,int]]{param($i,$id)
   if($script:once -and $i -eq 10){
     $script:once=$false
     if($mode -eq 'throw'){throw 'Injected interruption'}
     if($mode -eq 'ignore'){return}
   }
   $script:board[$i]=$id
 }
 $candidate=$plan.Clone()
 if($mode -eq 'bad'){$candidate[80]=0}
 $failed=$false
 try{[AnimalPriorityOnce.Plan]::Apply($dir.FullName,$candidate,$read,$writer)}catch{$failed=$true; if($mode -eq 'apply'){throw}}
 if($mode -eq 'apply'){
   if(($script:board -join ',') -ne ($plan -join ',') -or !(Test-Path "$dir/priority.done") -or (Get-Content "$dir/order-before.csv") -ne ($start -join ',')){throw 'bad application'}
   $script:board=$start.Clone()
   [AnimalPriorityOnce.Plan]::Apply($dir.FullName,$plan,$read,$write)
   if(($script:board -join ',') -ne ($start -join ',')){throw 'ran twice'}
 }else{
   if(!$failed -or ($script:board -join ',') -ne ($start -join ',') -or (Test-Path "$dir/priority.done")){throw "rollback $mode"}
   if($mode -ne 'bad' -and !(Test-Path "$dir/priority.running")){throw 'never reached write'}
 }
 "PASS $mode"
}
