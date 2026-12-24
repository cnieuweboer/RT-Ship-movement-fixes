using System;
using System.IO;
using System.Text;
using System.Globalization;
using Kingmaker.UnitLogic.Commands;
using Kingmaker.View.Mechanics.Entities;
using UnityEngine;

namespace LargeShipGridFix {
public static partial class Grid {
    // Capture value types during movement. Format and write once after the idle transition.
    struct TurnSample {
        public string stage;
        public int frame;
        public float time,simulation,previous,alpha,weight,applied,remaining,afterWaypoint,speed;
        public bool moving,rotated,locked;
        public Vector3 position,viewPosition,viewAngles,modelPosition,modelAngles;
    }
    sealed class TurnTrace {
        public TurnAnimation animation;
        public AbstractUnitEntityView view;
        public Transform model;
        public string header;
        public int count,idle,ticks;
        public readonly float[] initialSpeeds=new float[32];
        public readonly TurnSample[] samples=new TurnSample[384];
    }
    static TurnTrace turnTrace;
    static bool traceWarning;
    static void TraceProblem(Exception e){
        turnTrace=null;
        if(!traceWarning){traceWarning=true;Log("Turn diagnostics unavailable: "+e.Message);}
    }
    static void StartTurnTrace(TurnAnimation a){
        try{
            var view=a.agent.Unit;
            var hull=view.GetComponentInChildren<StarshipView>();
            var model=hull && hull.BaseRenderer ? hull.BaseRenderer.transform : null;
            var size=a.owner.SizeRect;
            turnTrace=new TurnTrace{animation=a,view=view,model=model,
                header=FormattableString.Invariant($"v1.17.0 {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} hull={size.Width}x{size.Height} smoothing={settings.SmoothTurns} start={a.owner.Orientation:F2} sweep={a.remainingAngle:F2} goal={a.target:F2} mesh={(model?model.name:"unavailable")}")};
            SampleTurn("start");
        }catch(Exception e){TraceProblem(e);}
    }
    static void BeforeTurnEnd(UnitMoveToProper __instance){
        if(turnTrace?.animation.command==__instance)SampleTurn("ending");
    }
    static void SampleTurn(string stage,float alpha=float.NaN,float previous=float.NaN,
                           float distance=float.NaN,float weight=float.NaN){
        var t=turnTrace;
        if(t==null)return;
        try{
            var a=t.animation;
            var root=t.view.transform;
            var sample=new TurnSample{
                stage=stage,frame=Time.frameCount,time=Time.realtimeSinceStartup,
                simulation=a.owner.Orientation,previous=previous,alpha=alpha,
                weight=a.weight,applied=weight,remaining=a.agent.RemainingDistance,afterWaypoint=distance,speed=a.agent.Speed,
                moving=a.agent.IsReallyMoving,rotated=a.owner.Movable.PreviousSimulationTick.HasRotation,
                locked=t.view.ForbidRotation,position=a.owner.Position,
                viewPosition=root.position,viewAngles=root.eulerAngles
            };
            if(t.model){sample.modelPosition=t.model.position;sample.modelAngles=t.model.eulerAngles;}
            if(stage=="tick" && t.ticks<t.initialSpeeds.Length)t.initialSpeeds[t.ticks++]=sample.speed;
            t.samples[t.count++ % t.samples.Length]=sample;
        }catch(Exception e){TraceProblem(e);}
    }
    static void LateTurnTrace(){
        var t=turnTrace;
        if(t==null)return;
        if(!master || !settings.TurnDiagnostics || !t.view){turnTrace=null;return;}
        SampleTurn("late");
        if(t.idle>0 && --t.idle==0)FinishTurnTrace("idle");
    }
    static void FinishTurnTrace(string reason){
        var t=turnTrace;
        if(t==null)return;
        turnTrace=null;
        try{
            var text=new StringBuilder();
            text.AppendLine(t.header+" end="+reason+" total="+t.count);
            text.Append("initialTickSpeeds");
            for(int i=0;i<t.ticks;i++)text.AppendFormat(CultureInfo.InvariantCulture," {0:F3}",t.initialSpeeds[i]);
            text.AppendLine();
            text.AppendLine("frame time stage moving rotated locked simYaw priorOrInputYaw alpha tickWeight applied remaining afterWaypoint simXYZ viewXYZ viewEulerXYZ meshXYZ meshEulerXYZ speed");
            for(int i=Math.Max(0,t.count-t.samples.Length);i<t.count;i++){
                var s=t.samples[i%t.samples.Length];
                text.AppendFormat(CultureInfo.InvariantCulture,
                    "{0} {1:F4} {2} {3} {4} {5} {6:F3} {7:F3} {8:F3} {9:F4} {10:F4} {11:F3} {12:F3} ",
                    s.frame,s.time,s.stage,s.moving,s.rotated,s.locked,s.simulation,s.previous,
                    s.alpha,s.weight,s.applied,s.remaining,s.afterWaypoint);
                text.Append(s.position.ToString("F3")).Append(' ').Append(s.viewPosition.ToString("F3"))
                    .Append(' ').Append(s.viewAngles.ToString("F3")).Append(' ').Append(s.modelPosition.ToString("F3"))
                    .Append(' ').Append(s.modelAngles.ToString("F3"))
                    .AppendFormat(CultureInfo.InvariantCulture," {0:F3}",s.speed).AppendLine();
            }
            var file=new FileInfo(Path.Combine(entry.Path,"TurnDiagnostics.log"));
            string block=text.ToString();
            if(file.Exists && file.Length+Encoding.UTF8.GetByteCount(block)>2097152)
                File.WriteAllText(file.FullName,block);
            else File.AppendAllText(file.FullName,block);
        }catch(Exception e){TraceProblem(e);}
    }
}
}
