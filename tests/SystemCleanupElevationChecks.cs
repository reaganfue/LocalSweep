using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LocalSweep;

internal static class SystemCleanupElevationChecks
{
    internal static async Task Windows(Action<string,bool> check,Action<string,Window> save)
    {
        // Supply a project location so opening this window never probes the user's default folders.
        const string sample=@"C:\LocalSweepFixture\Projects";
        var view=new ExtendedWindow(true,new(),sample,[sample]);
        try
        {
            view.Show();
            await view.Dispatcher.InvokeAsync(view.UpdateLayout,DispatcherPriority.Loaded);
            check("U1 system cleanup starts opt-in",view.Mode.SelectedIndex==0 &&
                view.SystemScope.IsChecked==false && !view.Review.IsEnabled && view.Order==null);
            view.SystemScope.IsChecked=true;
            view.UpdateLayout();
            var action=view.FindName("ElevateSystem") as Button;
            check("U1 single-item administrator action visible and disabled without a target",
                action is {IsVisible:true,IsEnabled:false} && action.ActualWidth>0 && action.ActualHeight>0 &&
                view.Results.Items.Count==0 && !view.Review.IsEnabled && view.Order==null);
            check("U1 disabled action explains single-item selection",
                action?.ToolTip is string reason && reason.Contains("選") && reason.Contains("一") &&
                ToolTipService.GetShowOnDisabled(action));
            save("systemCleanupOptIn",view);
            view.SystemScope.IsChecked=false;
            view.UpdateLayout();
            check("U1 opting out hides administrator action",action is {IsVisible:false,IsEnabled:false});
        }
        finally {view.Close();}

        var folder=Path.GetFullPath(Path.Combine("artifacts","system-"+Guid.NewGuid().ToString("N")));
        string At(string name)=>Path.Combine(folder,name);
        var roots=new RuleRoots(At("Local"),At("Roaming"),folder,At("Windows"),At("ProgramData"));
        string temp=Directory.CreateDirectory(At(@"Windows\Temp")).FullName;
        string path=Path.Combine(temp,"fixture.tmp");
        using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write)) stream.Write("fixture"u8);
        var old=DateTime.UtcNow.AddDays(-70);
        File.SetCreationTimeUtc(path,old);
        File.SetLastWriteTimeUtc(path,old);
        var stamp=FileIdentity.Inspect(path)!;
        var item=new SystemCleanupTarget(path,"windows.temp",temp,FileIdentity.Read(temp,directory:true)!.Value,
            stamp.Identity,stamp.Size,stamp.Created,stamp.Modified,stamp.Attributes,null);
        var scan=ExtendedRules.CleanAt(roots,true,false,default).Single(t=>t.Path==path);
        check("U1 original scan carries metadata only on the held row",ExtendedRules.Administrator() ?
            scan.Hold==null && scan.SystemItem==null :
            scan.Hold!=null && !scan.StillValid() && scan.SystemItem==item);
        await Protocol(item,check);
        await LocalPipe(item,check);
        await Ota(roots,check,save);
        await Helper(item,roots,check,save);
        await Interface(item,folder,check,save);
        check("U1 fixture untouched by simulated Shell",File.ReadAllText(path)=="fixture" && FileIdentity.Inspect(path)==stamp);
    }

    // The client writes into this output stream. Its reads come from a separate
    // scripted input, including truncated replies and a possibly delivered permit.
    private sealed class Channel(MemoryStream input,bool losePermit=false) : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token=default) =>
            input.ReadAsync(buffer,token);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken token=default)
        {
            if(losePermit && buffer.Length==1) throw new IOException();
            return base.WriteAsync(buffer,token);
        }
    }

    private static async Task LocalPipe(SystemCleanupTarget item,Action<string,bool> check)
    {
        var request=new SystemCleanupRequest(Guid.NewGuid(),item,[],[]);
        using var host=MaintenanceElevation.Open(request.Ticket,true);
        using var client=MaintenanceElevation.Client(request.Ticket,true);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token=timeout.Token;
        await Task.WhenAll(host.WaitForConnectionAsync(token),client.ConnectAsync(token));
        using var self=System.Diagnostics.Process.GetCurrentProcess();
        check("U1 same-process real pipe validates both process IDs and user tokens",
            MaintenanceElevation.GetNamedPipeClientProcessId(host.SafePipeHandle,out var peer) &&
            MaintenanceElevation.GetNamedPipeServerProcessId(client.SafePipeHandle,out var owner) &&
            SystemCleanupElevation.SameUser(self,peer) && SystemCleanupElevation.SameUser(self,owner) &&
            !SystemCleanupElevation.SameUser(self,peer+1));
        bool sent=false;
        var response=SystemCleanupElevation.ExchangeAsync(host,request,()=>sent=true,token);
        var received=await SystemCleanupElevation.ReadAsync<SystemCleanupRequest>(client,token);
        check("U1 no permit before ready on a local pipe",!sent && received.Target==item && received.Ticket==request.Ticket);
        var ready=new SystemCleanupReply(request.Ticket,received.Target,"Ready");
        await SystemCleanupElevation.WriteAsync(client,ready,token);
        var permit=new byte[1];
        await client.ReadExactlyAsync(permit,token);
        await SystemCleanupElevation.WriteAsync(client,ready with {State="Failed"},token);
        check("U1 exactly one permit and no fabricated success on local pipe",
            (await response).State=="Failed" && sent && permit[0]==1);
    }

    private static async Task Protocol(SystemCleanupTarget item,Action<string,bool> check)
    {
        var ticket=Guid.NewGuid();
        var start=SystemCleanupElevation.LaunchInfo(@"C:\Fixture\LocalSweep.exe",ticket);
        var args=start.ArgumentList.ToArray();
        check("U1 launch arguments identify the actual parent",args.Length==3 &&
            args[1]==Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) &&
            SystemCleanupElevation.Parse(args)==null);
        args[1]="2147483646";
        check("U1 runas sends only PID and ticket, no path or command",
            start.Verb=="runas" && start.UseShellExecute && args.Length==3 &&
            SystemCleanupElevation.Parse(args)==(2147483646,ticket) &&
            SystemCleanupElevation.Parse([..args,item.Path])==null &&
            SystemCleanupElevation.Parse([args[0],"0",args[2]])==null &&
            SystemCleanupElevation.Parse([args[0],args[1],Guid.Empty.ToString("N")])==null);
        check("U1 same SID and PID mandatory",SystemCleanupElevation.SamePeer(1,1,"A","A") &&
            !SystemCleanupElevation.SamePeer(1,2,"A","A") && !SystemCleanupElevation.SamePeer(1,1,"A","B") &&
            !SystemCleanupElevation.SamePeer(1,1,null,null));

        foreach(string scenario in new[]{"success","declined","premature","changed","lostBefore","wrongReady","lostDuring",
            "lostAfter","oldTicket","otherTarget","missingSize","wrongSize","invalidState","cancelAfter","reusePermit"})
        {
            int sent=0,permits=0;
            var session=new SystemCleanupSession(async (request,permit,token)=>
            {
                sent++;
                using var input=new MemoryStream();
                var ready=new SystemCleanupReply(request.Ticket,item,"Ready");
                var final=ready with {State="Recycled",RecycledBytes=item.Size};
                if(scenario!="lostBefore")
                    await SystemCleanupElevation.WriteAsync(input,scenario switch
                    {
                        "declined"=>ready with {State="Cancelled"},
                        "premature"=>final,
                        "wrongReady"=>ready with {Ticket=ticket},
                        _=>ready
                    },token);
                if(scenario is not ("lostAfter" or "lostBefore"))
                    await SystemCleanupElevation.WriteAsync(input,scenario switch
                    {
                        "oldTicket"=>final with {Ticket=ticket},
                        "otherTarget"=>final with {Target=item with {Size=item.Size+1}},
                        "missingSize"=>final with {RecycledBytes=null},
                        "wrongSize"=>final with {RecycledBytes=item.Size+1},
                        "changed"=>ready with {State="Failed"},
                        "invalidState"=>ready with {State="Cancelled"},
                        _=>final
                    },token);
                input.Position=0;
                using var channel=new Channel(input,scenario=="lostDuring");
                return await SystemCleanupElevation.ExchangeAsync(channel,request,()=>
                {
                    permits++;
                    permit();
                    if(scenario=="cancelAfter") throw new OperationCanceledException();
                    if(scenario=="reusePermit") permit();
                },token);
            });
            bool before=scenario is "declined" or "premature" or "lostBefore" or "wrongReady";
            string expected=scenario switch
            {
                "success"=>"Recycled","changed"=>"Failed","declined"=>"Cancelled",
                _=>before ? "Blocked" : "Unknown"
            };
            string result=await session.RunAsync(item,new(),default);
            check("U1 pipe "+scenario,result==expected && permits==(before ? 0 : 1) && session.Locked==(expected=="Unknown"));
            if(expected=="Unknown")
                check("U1 lock prevents another ticket "+scenario,await session.RunAsync(item,new(),default)=="Blocked" && sent==1);
        }
        using var cancelled=new CancellationTokenSource();
        cancelled.Cancel();
        int launches=0;
        var refused=new SystemCleanupSession((_,_,_)=>{launches++;throw new System.ComponentModel.Win32Exception(1223);});
        check("U1 cancelled before launch or at UAC leaves session usable",
            await refused.RunAsync(item,new(),cancelled.Token)=="Cancelled" && launches==0 &&
            await refused.RunAsync(item,new(),default)=="Cancelled" && launches==1 && !refused.Locked);
        using var oversized=new MemoryStream(BitConverter.GetBytes(int.MaxValue));
        bool rejected=false;
        try {await SystemCleanupElevation.ReadAsync<SystemCleanupRequest>(oversized,default);}
        catch(InvalidDataException){rejected=true;}
        check("U1 oversized frame rejected",rejected);
    }

    private static async Task Ota(RuleRoots roots,Action<string,bool> check,Action<string,Window> save)
    {
        const string task="123456789abcdef0123456789abcdef0";
        string home=Path.Combine(roots.ProgramData,@"NVIDIA Corporation\NVIDIA app\UpdateFramework");
        string root=Path.Combine(home,"ota-artifacts"), parent=Path.Combine(root,"display");
        var job=Directory.CreateDirectory(Path.Combine(parent,task)).FullName;
        var status=Directory.CreateDirectory(Path.Combine(home,@"status\display")).FullName;
        string queue=Path.Combine(status,"download.json"),after=Path.Combine(status,"postprocessing.json");
        File.WriteAllText(queue,"[]");
        File.WriteAllText(after,"[]");
        var payload=Path.Combine(job,"driver.cab");
        File.WriteAllText(payload,"demo");
        var old=DateTime.UtcNow.AddDays(-120);
        File.SetCreationTimeUtc(payload,old);
        File.SetLastWriteTimeUtc(payload,old);
        Directory.SetCreationTimeUtc(job,old);
        Directory.SetLastWriteTimeUtc(job,old);
        var target=ScopeProof.DescribeSystemFolder(job,root,FileIdentity.Read(parent,directory:true)!.Value,
            FileIdentity.Read(job,directory:true)!.Value,default);
        var scan=ExtendedRules.CleanAt(roots,true,false,default,new(Nvidia:true)).Single(t=>t.Path==job);
        check("U1 OTA original full tree with identity and time",target.Size==4 &&
            (ExtendedRules.Administrator() ? scan.StillValid() : scan.SystemItem==target && !scan.StillValid()));
        var request=new SystemCleanupRequest(Guid.NewGuid(),target,[],[]);
        CleanupExecution? Prepare(SystemCleanupRequest input)=>SystemCleanupElevation.Prepare(input,request.Ticket,true,
            ()=>roots,()=>[],default);
        check("U1 OTA invalid digest and excluded child rejected",
            Prepare(request with {Target=target with {Tree=new string('0',64)}})==null &&
            Prepare(request with {Excluded=[payload]})==null);
        foreach(var file in new[]{queue,after})
        {
            File.WriteAllText(file,"[{\"taskId\":\""+task+"\"}]");
            check("U1 OTA rejects pinned "+Path.GetFileName(file),Prepare(request)==null);
            File.WriteAllText(file,"[]");
        }
        var order=Prepare(request) ?? throw new InvalidDataException("Missing eligible OTA fixture");
        bool disclosed=false;
        bool confirmed=SystemCleanupElevation.Confirm(order,()=>true,dialog=>
        {
            disclosed=dialog.ExtraText.Text.Contains("1 個資料夾") && dialog.ExtraText.Text.Contains("全部內容") &&
                !dialog.Accept.IsEnabled;
            save("systemCleanupFolder",dialog);
            dialog.ExtraConsent.IsChecked=true;
            disclosed&=!dialog.Accept.IsEnabled;
            dialog.Acknowledge.IsChecked=true;
            if(dialog.Accept.IsEnabled) dialog.Accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            else dialog.DialogResult=false;
        });
        var bin=new TestBin {Handler=work=>new(Outcome.Recycled,"fixture",
            new([1],job[..3]+@"$Recycle.Bin\fixture\$Rota",target.Parent){Original=work.File})};
        var report=await order.RunAsync(bin,null,default);
        check("U1 OTA exact reviewed tree reaches a single fake receiver",
            confirmed && bin.Calls.Count==1 && SystemCleanupElevation.Result(request,report).State=="Recycled");
        var stale=Prepare(request)!;
        stale.ConfirmExtra();
        var empty=Directory.CreateDirectory(Path.Combine(job,"new")).FullName;
        Directory.SetCreationTimeUtc(empty,old);
        Directory.SetLastWriteTimeUtc(empty,old);
        Directory.SetLastWriteTimeUtc(job,target.Modified);
        await stale.RunAsync(bin,null,default);
        check("U1 OTA new empty directory blocks preparation and last-mile dispatch",
            Prepare(request)==null && bin.Calls.Count==1 && File.ReadAllText(payload)=="demo");
        check("U1 OTA explicit whole folder disclosure",disclosed);
    }

    private static async Task Helper(SystemCleanupTarget item,RuleRoots roots,Action<string,bool> check,Action<string,Window> save)
    {
        var request=new SystemCleanupRequest(Guid.NewGuid(),item,[],[]);
        CleanupExecution? Prepare(SystemCleanupRequest input,bool admin=true,string[]? saved=null)=>
            SystemCleanupElevation.Prepare(input,request.Ticket,admin,()=>roots,()=>saved ?? [],default);
        using var wire=new MemoryStream();
        await SystemCleanupElevation.WriteAsync(wire,request,default);
        wire.Position=0;
        var replay=await SystemCleanupElevation.ReadAsync<SystemCleanupRequest>(wire,default);
        check("U1 request round trip carries no capability",replay.Target==item && replay.Ticket==request.Ticket &&
            replay.Excluded.Length==0 && replay.NoRead.Length==0 && Prepare(replay)!=null);
        check("U1 mismatched ticket or rights rejected",Prepare(request with {Ticket=Guid.NewGuid()})==null &&
            Prepare(request,false)==null);
        foreach(var (label,changed) in new (string,SystemCleanupTarget)[]
        {
            ("no identity",item with {Identity=default}),("no parent",item with {Parent=default}),
            ("different parent",item with {Parent=item.Parent with {Index=item.Parent.Index+1}}),
            ("different identity",item with {Identity=item.Identity with {Index=item.Identity.Index+1}}),
            ("length",item with {Size=item.Size+1}),("created",item with {Created=item.Created.AddTicks(1)}),
            ("modified",item with {Modified=item.Modified.AddTicks(1)}),
            ("attributes",item with {Attributes=item.Attributes|FileAttributes.ReadOnly}),
            ("wrong root",item with {Root=roots.Windows}),("wrong rule",item with {Rule="extra.ota"}),
            ("different file rule",item with {Rule="extra.任意規則"}),
            ("outside fixed scope",item with {Root=roots.Local,Path=Path.Combine(roots.Local,"fixture.tmp")}),
            ("relative segments",item with {Path=Path.Combine(item.Root,@"..\Temp\fixture.tmp")})
        }) check("U1 helper rejects "+label,Prepare(request with {Target=changed})==null);
        var exclusions=MainWindow.CleanupExclusions(new(),[item.Path],null);
        check("U1 duplicate protection, manual and persisted exclusions independently enforced",
            Prepare(request with {Excluded=exclusions.Entries})==null && Prepare(request with {Excluded=[item.Root]})==null &&
            Prepare(request,saved:[item.Path])==null);
        bool touched=false;
        try
        {
            var denied=SystemCleanupElevation.Prepare(request with {NoRead=[item.Root]},request.Ticket,true,
                ()=>{touched=true;return roots;},()=>{touched=true;return [];},default);
            check("U1 no-read precedes settings, catalogs and target probes",denied==null && !touched &&
                ProtectedPaths.NoRead(item.Path));
        }
        finally {ProtectedPaths.RemoveNoRead(item.Root);}
        var order=Prepare(request)!;
        check("U1 fixed rule prepares exactly one fresh proof",order.Items.Count==1 &&
            order.Items[0].Proof?.MatchesSystemItem(item)==true && order.ExtraCount==1);
        var bin=new TestBin { Handler=work=>new(Outcome.Recycled,"fixture",
            new([1],item.Path[..3]+@"$Recycle.Bin\fixture\$Rabc.tmp",item.Parent){Original=work.File}) };
        bool disabled=false,one=false,fileOnly=false;
        bool confirmed=SystemCleanupElevation.Confirm(order,()=>true,dialog=>
        {
            disabled=!dialog.Accept.IsEnabled && dialog.ExtraConsent.IsChecked==false && dialog.Acknowledge.IsChecked==false;
            one=dialog.Files.Items.Count==1 && dialog.Warning.Text.Contains("主視窗沒有復原憑據");
            fileOnly=dialog.ExtraText.Text.Contains("1 個檔案") && !dialog.ExtraText.Text.Contains("目錄") &&
                !dialog.ExtraText.Text.Contains("資料夾");
            save("systemCleanupConfirm",dialog);
            dialog.ExtraConsent.IsChecked=true;
            disabled&=!dialog.Accept.IsEnabled;
            dialog.Acknowledge.IsChecked=true;
            if(dialog.Accept.IsEnabled) dialog.Accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            else dialog.DialogResult=false;
        });
        check("U1 file confirmation describes only one file",fileOnly);
        check("U1 explicit single and additional consent required",confirmed && disabled && one && bin.Calls.Count==0);
        var report=await order.RunAsync(bin,null,default);
        var reply=SystemCleanupElevation.Result(request,report);
        check("U1 exact live receipt only, no recovery capability serialized",
            bin.Calls is [{Confirmed:true}] && reply.State=="Recycled" && reply.RecycledBytes==item.Size &&
            !System.Text.Json.JsonSerializer.Serialize(reply).Contains("$Recycle"));
        bool rejected=false;
        try {await order.RunAsync(bin,null,default);}
        catch(InvalidOperationException){rejected=true;}
        check("U1 approved order cannot be resubmitted",rejected && bin.Calls.Count==1);
        var row=report.Rows.Single();
        string Receipt(RecycleReceipt? receipt)=>SystemCleanupElevation.Result(request,
            report with {Rows=[row with {Result=row.Result with {Receipt=receipt}}]}).State;
        check("U1 missing, consumed, or wrong original receipt is unknown",
            Receipt(null)=="Unknown" && Receipt(new([1],row.Result.Receipt!.BinPath,item.Parent)
                {Original=row.Item.File,Consumed=true})=="Unknown" &&
            Receipt(new([1],row.Result.Receipt.BinPath,item.Parent){Original=row.Item.File with {}})=="Unknown");
        var stale=Prepare(request)!;
        stale.ConfirmExtra();
        using(var locked=File.Open(item.Path,FileMode.Open,FileAccess.Read,FileShare.None))
        {
            var failure=await stale.RunAsync(bin,null,default);
            check("U1 change between approval and execution stops before Shell",
                SystemCleanupElevation.Result(request,failure).State=="Failed" && bin.Calls.Count==1);
        }
        check("U1 disconnected confirmation not displayed",!SystemCleanupElevation.Confirm(Prepare(request)!,()=>false));
    }

    private static async Task Interface(SystemCleanupTarget item,string folder,Action<string,bool> check,Action<string,Window> save)
    {
        var parent=new MainWindow(new Scanner([]),new TestBin(),()=>[])
        {
            ReadScan=(_,_,_,_)=>Task.FromResult(new Batch(null,new Preview([],0),null,null))
        };
        var tickets=new List<Guid>();
        var session=new SystemCleanupSession(async (request,permit,token)=>
        {
            tickets.Add(request.Ticket);
            switch(tickets.Count)
            {
                case 1:
                    await Task.Delay(Timeout.Infinite,token);
                    throw new InvalidOperationException();
                case 2:
                    return new(request.Ticket,request.Target,"Cancelled");
                case 3:
                    permit();
                    return new(request.Ticket,request.Target,"Recycled",request.Target.Size);
                default:
                    permit();
                    throw new IOException();
            }
        });
        int scans=0;
        IEnumerable<ExtendedTarget> Scan(bool system,bool media,CancellationToken token,ExtendedOptions options)
        {
            scans++;
            if(!system) return [];
            return [new(item.Path,"系統","Windows 暫存，超過保留期限。",false,()=>false,
                "請選取此列再按管理員回收此項。"){SystemItem=item},
                new(Path.Combine(folder,"held"),"系統","僅盤點",true,()=>false,"僅供查看。"),
                new(Path.Combine(folder,"other"),"使用者","其他項目",true,()=>true)];
        }
        var view=new ExtendedWindow(true,new(),folder,[folder])
        {
            SystemSession=session,ReadClean=Scan,InvalidateSystem=parent.InvalidateSystemResults
        };
        try
        {
            parent.Show();
            parent.Target.Text=folder;
            void Preview()
            {
                parent.QuickScan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                parent.NavHome.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                check("U1 parent has a current scan",parent.CompareScan.IsEnabled && parent.RecentResult.ToolTip!=null);
            }
            void Press()=>view.ElevateSystem.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            async Task Settled()
            {
                while(view.Stop.IsEnabled) await Task.Delay(15,timeout.Token);
                view.UpdateLayout();
            }
            async Task Rescan()
            {
                view.Scan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Settled();
                view.Results.SelectedIndex=0;
                view.UpdateLayout();
            }
            Preview();
            view.Owner=parent;
            view.Show();
            view.SystemScope.IsChecked=true;
            await Rescan();
            view.Results.SelectedIndex=1;
            Press();
            check("U1 retained row never elevates",!view.ElevateSystem.IsEnabled && tickets.Count==0);
            view.Results.SelectedIndex=0;
            view.Select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Press();
            check("U1 batch selection cannot include or dispatch elevated item",!view.ElevateSystem.IsEnabled &&
                view.Review.IsEnabled && tickets.Count==0 && view.Totals.Text.Contains("已選 1"));
            view.Clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            view.Search.Text="held";
            Press();
            check("U1 hidden target not sent",!view.ElevateSystem.IsEnabled && tickets.Count==0);
            view.Search.Clear();
            view.Results.SelectedIndex=0;
            check("U1 select single eligible row with path and impact",view.ElevateSystem.IsEnabled &&
                !view.Review.IsEnabled && view.Detail.Text.Contains(item.Path) && view.Detail.Text.Contains("Windows 暫存"));
            save("systemCleanupReady",view);
            Press();
            Press();
            check("U1 busy state prevents duplicate dispatch",view.Stop.IsEnabled && !view.ElevateSystem.IsEnabled &&
                !view.Scan.IsEnabled && tickets.Count==1 && await session.RunAsync(item,new(),default)=="Blocked");
            view.Stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settled();
            check("U1 stopping before permit keeps scan and selection",!session.Locked &&
                view.Results.Items.Count==3 && view.Results.SelectedIndex==0 && view.ElevateSystem.IsEnabled &&
                view.Notice.Text.Contains("取消") && parent.CompareScan.IsEnabled);
            Press();
            await Settled();
            check("U1 rejection retains list and rows",view.ElevateSystem.IsEnabled && view.Results.Items.Count==3 &&
                view.Results.SelectedIndex==0 && view.Notice.Text.Contains("保留清單") && tickets.Count==2);
            save("systemCleanupDeclined",view);
            Press();
            await Settled();
            check("U1 success clears both scans with no parent restoration ticket",
                view.Results.Items.Count==0 && !view.ElevateSystem.IsEnabled && view.Order==null &&
                view.Notice.Text.Contains("已核實回收") && view.Notice.Text.Contains("主視窗沒有復原憑據") &&
                !parent.CompareScan.IsEnabled && parent.RecentResult.ToolTip==null && parent.History.Batches.Items.Count==0 &&
                !session.Locked && tickets.Distinct().Count()==3);
            save("systemCleanupDone",view);
            view.Owner=null;
            Preview();
            view.Owner=parent;
            await Rescan();
            check("U1 next target needs a fresh scan and action",view.ElevateSystem.IsEnabled && scans==2 && tickets.Count==3);
            Press();
            await Settled();
            check("U1 indeterminate clears both scans and locks subsequent actions",session.Locked &&
                view.Results.Items.Count==0 && !parent.CompareScan.IsEnabled && view.Notice.Text.Contains("勿重送") &&
                parent.NoticeText.Text.Contains("結果不明") && tickets.Distinct().Count()==4);
            save("systemCleanupUnknown",view);
            await Rescan();
            Press();
            check("U1 lock outlives rescan",!view.ElevateSystem.IsEnabled && tickets.Count==4);
            view.Close();
            var again=new ExtendedWindow(true,new(),folder,[folder]) {ReadClean=Scan,SystemSession=session};
            try
            {
                again.Show();
                again.SystemScope.IsChecked=true;
                again.Scan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while(again.Stop.IsEnabled) await Task.Delay(15,timeout.Token);
                again.Results.SelectedIndex=0;
                again.ElevateSystem.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                check("U1 lock outlives window",!again.ElevateSystem.IsEnabled && tickets.Count==4);
            }
            finally {again.Close();}
        }
        finally
        {
            if(view.IsVisible) view.Close();
            parent.Close();
        }
    }
}
