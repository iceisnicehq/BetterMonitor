using System;
using BetterMonitor;

internal static class SensorRecoveryTest
{
    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new Exception(detail);
    }

    private static void Main()
    {
        Require(SensorRecoveryPolicy.KnownError("Error getting hardware monitoring data!"),"Missing native monitoring error.");
        Require(SensorRecoveryPolicy.KnownError("Index was outside the bounds of the array."),"Missing managed sensor error.");
        Require(!SensorRecoveryPolicy.KnownError("Index was outside the bounds of the array. Retry?") &&
                !SensorRecoveryPolicy.KnownError(null),"Matched unrelated text.");

        var policy=new SensorRecoveryPolicy(false);
        Func<long,bool,bool,SensorAction> poll=(now,error,busy)=>policy.Observe(now,error,true,busy,false);
        Require(poll(0,false,false)==SensorAction.None,"Healthy app affected.");
        Require(poll(1,true,false)==SensorAction.Dismiss,"First dialog did not get a single retry.");
        Require(poll(2500,false,false)==SensorAction.None,"Transient error restarted the host.");
        Require(poll(20000,true,false)==SensorAction.Dismiss,"Stale incident was reused.");
        Require(poll(21500,true,false)==SensorAction.None,"No settling interval.");
        Require(poll(24500,true,true)==SensorAction.None,"Restarted during protected work.");
        Require(poll(25500,true,false)==SensorAction.Restart,"Did not retry after protected work.");
        Require(policy.Observe(26000,true,false,false,false)==SensorAction.Dismiss,"Manual Exit caused a relaunch.");

        var quiet=new SensorRecoveryPolicy(false);
        Func<long,bool,bool,int,SensorAction> report=(now,error,busy,frame)=>
            quiet.Observe(now,error,true,busy,frame!=0,error,frame);
        Require(report(0,true,false,42)==SensorAction.Dismiss,"First native signal caused a restart.");
        report(800,true,false,42);
        Require(quiet.QuietPending,"Lost a rapid repeat.");
        Require(report(4200,false,false,42)==SensorAction.Restart,"A stale frame incorrectly canceled recovery.");
        report(6000,true,false,44);
        report(7000,true,false,44);
        Require(report(11000,false,false,46)==SensorAction.None && !quiet.QuietPending,
            "A newer healthy reading did not cancel pending recovery.");
        report(20000,true,true,0);
        report(21000,true,true,0);
        report(33000,false,true,0);
        Require(report(37000,false,false,0)==SensorAction.None && !quiet.QuietPending,"Expired error restarted an idle host.");
        report(38000,true,false,0);
        quiet.ResetIncident();
        Require(report(42500,true,false,0)==SensorAction.Dismiss,"Turning recovery back on reused a stale incident.");

        var guard=new SensorRecoveryPolicy(true);
        for (int i=0;i<650000;i+=1000)
            Require(guard.Observe(i,true,true,false,false)==SensorAction.Dismiss,"Persistent errors looped through restarts.");
        for (int i=650000;i<900000;i+=1000) guard.Observe(i,false,true,false,true);
        guard.Observe(1200000,false,true,false,true);
        Require(guard.CoolingDown,"Sleeping through the cooldown rearmed the restart.");
        guard.Observe(1201000,false,true,false,false);
        for (int i=1202000;i<1502000;i+=1000) guard.Observe(i,false,true,false,true);
        Require(guard.CoolingDown,"Missing samples did not reset the cooldown.");
        guard.Observe(1502000,false,true,false,true);
        Require(!guard.CoolingDown,"Healthy readings never rearmed recovery.");
        Console.WriteLine("Sensor errors, transient retry, manual Exit, protected work, cooldown and rearm passed.");
    }
}
