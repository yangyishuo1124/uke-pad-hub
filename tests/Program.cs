using UkePadHub;
using Microsoft.Win32;

static void Check(bool pass, string scenario)
{
    if (!pass) throw new Exception(scenario);
    Console.WriteLine("PASS: " + scenario);
}

string path = @"Software\UkePadHub.Tests-" + Guid.NewGuid().ToString("N");
try
{
    using (var service = new KeyboardService(path))
    {
        Check(service.Rules.Count==2,"first-run defaults");
        service.Delete(0);
    }
    using (var reopened = new KeyboardService(path))
    {
        Check(reopened.Rules.Count==1 && reopened.Rules[0].Action==9,"delete single; preserve other");
        reopened.Delete(0);
    }
    using (var empty = new KeyboardService(path))
    {
        Check(empty.Rules.Count==0,"delete final rule; restart empty");
        empty.Add(new KeyboardRule(65,2,0,true));
        empty.Add(new KeyboardRule(65,3,0,true));
    }
    using (var again = new KeyboardService(path))
        Check(again.Rules.Count==1 && again.Rules[0].Action==3,"recreate and deduplicate");
    using (var key = Registry.CurrentUser.CreateSubKey(path))
    {
        key.DeleteValue("KbdBlDefaultsSeeded",false);
        key.SetValue("RuleCount",0);
    }
    using var legacy = new KeyboardService(path);
    Check(legacy.Rules.Count==0,"explicit legacy zero without seed marker");
}
finally { Registry.CurrentUser.DeleteSubKey(path,false); }
var signal = new StableSignal<int>(500);
Check(!signal.Changed(0,0) && !signal.Changed(0,1000),"quiet startup");
Check(!signal.Changed(1,1100) && !signal.Changed(0,1200) && !signal.Changed(1,1800),"reject bounce");
Check(signal.Changed(1,2400) && !signal.Changed(1,3200),"one rising edge");
Check(!signal.Changed(2,3300) && !signal.Changed(null,4000) && !signal.Changed(2,4800) && signal.Changed(2,5400),"unknown cancels pending");
