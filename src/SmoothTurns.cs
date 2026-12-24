using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using Kingmaker.Code.Enums.Helper;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Pathfinding;
using Kingmaker.UnitLogic.Commands;
using Kingmaker.View;
using Kingmaker.View.Mechanics.Entities;
using UnityEngine;

namespace LargeShipGridFix {
public static partial class Grid {
    sealed class TurnAnimation {
        public StarshipEntity owner;
        public UnitMovementAgentShip agent;
        public float target, remainingAngle, span, previous, weight;
        public UnitMoveToProper command;
    }
    static TurnAnimation smoothTurn;
    static UnitMoveToProper accelerationMove;
    static void InstallSmoothTurns(Harmony h){
        h.Patch(AccessTools.Method(typeof(UnitMovementAgentShip),"InitAcceleration"),postfix:Hook(nameof(AdjustAcceleration)));
        h.Patch(AccessTools.Method(typeof(UnitMoveToProper),"OnStart"),postfix:Hook(nameof(StartSmoothTurn)));
        h.Patch(AccessTools.Method(typeof(UnitMoveToProper),"OnEnded"),prefix:Hook(nameof(BeforeTurnEnd)),postfix:Hook(nameof(EndSmoothTurn)));
        h.Patch(AccessTools.Method(typeof(UnitMovementAgentShip),"TickMovement"),postfix:Hook(nameof(TrackSmoothTurn)),
                transpiler:Hook(nameof(ArrivalIL)));
        h.Patch(AccessTools.Method(typeof(ViewInterpolationHelper),"Interpolate"),postfix:Hook(nameof(DrawSmoothTurn)));
    }
    static void StartSmoothTurn(UnitMoveToProper __instance){
        if(!master || (!settings.SmoothTurns && !settings.GradualAcceleration && !settings.TurnDiagnostics) || !InBattle() ||
           !(__instance.Executor is StarshipEntity s) || !LargeFlagship(s))return;
        FinishTurnTrace("next move");
        smoothTurn=null;
        accelerationMove=null;
        if(!LongHull(s.SizeRect) || !(s.MovementAgent is UnitMovementAgentShip agent) ||
           !agent.IsReallyMoving || agent.Path!=__instance.ForcedPath)return;
        if(!agent.IsCharging && agent.Path!=null && (settings.GradualAcceleration || settings.TurnDiagnostics))
            accelerationMove=__instance;
        if(!settings.SmoothTurns && !settings.TurnDiagnostics)return;
        var points=agent.Path?.vectorPath;
        var final=agent.FinalDirection;
        if(points==null || points.Count<2 || final.sqrMagnitude<0.001f)return;

        // Unwrap successive legs so mirrored half-turns retain opposite signs.
        float heading=s.Orientation, sweep=0;
        for(int i=1;i<points.Count;i++){
            var leg=points[i]-points[i-1];
            if(leg.x*leg.x+leg.z*leg.z<0.0001f)continue;
            float next=Mathf.Atan2(leg.x,leg.z)*Mathf.Rad2Deg;
            sweep+=Mathf.DeltaAngle(heading,next);
            heading=next;
        }
        var facing=CustomGraphHelper.AdjustDirection(final);
        float target=Mathf.Atan2(facing.x,facing.z)*Mathf.Rad2Deg;
        sweep+=Mathf.DeltaAngle(heading,target);
        bool turning=Mathf.Abs(sweep)>=1f;
        if(!turning && !settings.TurnDiagnostics)return;
        var animation=new TurnAnimation{owner=s,agent=agent,target=target,remainingAngle=sweep,command=__instance};
        if(turning && settings.SmoothTurns)smoothTurn=animation;
        if(settings.TurnDiagnostics)StartTurnTrace(animation);
    }
    // Keep at least half the original cruise distance. Short paths can
    // already have overlapping phases, in which case leave them alone.
    static void ExtendPhases(float length,ref float accelEnd,ref float brakeStart){
        if(!(0f<accelEnd && accelEnd<brakeStart && brakeStart<length) || float.IsInfinity(length))return;
        float braking=length-brakeStart;
        float extra=Math.Min(0.25f,0.5f*(brakeStart-accelEnd)/(accelEnd+braking));
        accelEnd+=extra*accelEnd;
        brakeStart-=extra*braking;
    }
    static void AdjustAcceleration(UnitMovementAgentShip __instance,System.Collections.Generic.List<Vector3> ___m_ShipWaypoints,
                                   ref float ___m_EndOfAccelerationPhase,ref float ___m_StartOfSlowdownPhase){
        var move=accelerationMove;
        if(move==null || !master || !ReferenceEquals(move.Executor?.MovementAgent,__instance))return;
        if(__instance.IsCharging || __instance.Path==null || __instance.Path!=move.ForcedPath || !InBattle())return;
        float length=0f;
        for(int i=1;i<___m_ShipWaypoints.Count;i++)
            length+=Vector3.Distance(___m_ShipWaypoints[i-1],___m_ShipWaypoints[i]);
        float accel=___m_EndOfAccelerationPhase,brake=___m_StartOfSlowdownPhase;
        if(settings.GradualAcceleration)
            ExtendPhases(length,ref ___m_EndOfAccelerationPhase,ref ___m_StartOfSlowdownPhase);
        if(turnTrace?.animation.command==move)
            turnTrace.header+=FormattableString.Invariant($" gradual={settings.GradualAcceleration} length={length:F3} accelEnd={accel:F3}->{___m_EndOfAccelerationPhase:F3} brakeStart={brake:F3}->{___m_StartOfSlowdownPhase:F3}");
    }
    const float NativeArrival=0.05f;
    static IEnumerable<CodeInstruction> ArrivalIL(IEnumerable<CodeInstruction> instructions,ILGenerator generator){
        // Cap the speed after the native minimum-speed clamp. Carry the matching
        // arrival tolerance only within this tick, never on the shared agent.
        var code=new List<CodeInstruction>(instructions);
        var speed=AccessTools.Field(typeof(UnitMovementAgentBase),"m_Speed");
        var last=AccessTools.PropertyGetter(typeof(UnitMovementAgentShip),"OnLastSegment");
        var state=AccessTools.Field(typeof(UnitMovementAgentShip),"m_AccelerationState");
        var tolerance=generator.DeclareLocal(typeof(float));
        int stores=0,checks=0;
        for(int i=0;i<code.Count;i++){
            var op=code[i];
            if(op.opcode==OpCodes.Stfld && Equals(op.operand,speed)){
                stores++;
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Call,last);
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldfld,state);
                yield return new CodeInstruction(OpCodes.Ldloca,tolerance);
                yield return new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(Grid),nameof(ArrivalSpeed)));
            }
            if(stores==1 && op.opcode==OpCodes.Ldc_R4 && Equals(op.operand,NativeArrival) &&
               i+2<code.Count && code[i+1].opcode==OpCodes.Clt && code[i+2].opcode==OpCodes.Or){
                checks++;
                op.opcode=OpCodes.Ldloc;
                op.operand=tolerance;
            }
            yield return op;
        }
        if(stores!=1 || checks!=1)throw new InvalidOperationException("Ship arrival flow changed: speed stores="+stores+", arrival checks="+checks);
    }
    static float ApproachSpeed(float speed,float maxSpeed,float distance,float cellSize,float dt){
        float target=Math.Min(speed,maxSpeed*0.10f);
        float eased=Mathf.Lerp(speed,target,TurnWeight(distance,cellSize*0.5f));
        return Math.Min(eased,distance/dt);
    }
    static float ArrivalSpeed(float speed,UnitMovementAgentShip agent,float dt,bool last,int state,out float tolerance){
        tolerance=NativeArrival;
        const int slowDown=2; // private ShipAccelerationState.SlowDown
        var move=accelerationMove;
        if(!last || state!=slowDown || move==null || !master || !settings.GradualAcceleration ||
           dt<=0f || agent.IsCharging || agent.Path==null || agent.Path!=move.ForcedPath ||
           !ReferenceEquals(move.Executor?.MovementAgent,agent))return speed;
        // RemainingDistance can go negative on curved routes before the ship arrives.
        var pos=move.Executor.Position;
        float distance=Vector2.Distance(agent.NextWaypoint,new Vector2(pos.x,pos.z));
        float cell=GraphParamsMechanicsCache.GridCellSize;
        if(distance>cell*0.5f)return speed;
        tolerance=0.0005f;
        return ApproachSpeed(speed,agent.MaxSpeed,distance,cell,dt);
    }
    static void EndSmoothTurn(UnitMoveToProper __instance){
        if(accelerationMove==__instance)accelerationMove=null;
        if(turnTrace?.animation.command==__instance){
            SampleTurn("ended");
            if(turnTrace!=null)turnTrace.idle=16;
        }
        if(smoothTurn?.command==__instance)smoothTurn.command=null;
    }
    static float TurnWeight(float remaining,float span){
        float t=Mathf.Clamp01(1f-remaining/span);
        return t*t*(3f-2f*t);
    }
    static void TrackSmoothTurn(UnitMovementAgentShip __instance,float ___m_RemainingPathDistance){
        if(turnTrace!=null && ReferenceEquals(turnTrace.animation.agent,__instance))
            SampleTurn("tick",distance:___m_RemainingPathDistance);
        var a=smoothTurn;
        if(a==null || !ReferenceEquals(a.agent,__instance))return;
        a.previous=a.weight;
        if(!__instance.IsReallyMoving)return;
        // Distance along the curved path, even if a U-turn comes back near its start.
        var pos=a.owner.Position;
        float left=___m_RemainingPathDistance+Vector2.Distance(__instance.NextWaypoint,new Vector2(pos.x,pos.z));
        if(a.span==0){
            float cells=Mathf.Max(a.owner.SizeRect.Height-a.owner.SizeRect.Width,Mathf.Abs(a.remainingAngle)/45f);
            a.span=Mathf.Max(0.01f,Mathf.Min(left,cells*GraphParamsMechanicsCache.GridCellSize));
        }
        a.weight=Mathf.Max(a.weight,TurnWeight(left,a.span));
    }
    static float BlendTurn(float yaw,float target,ref float remainingAngle,float weight){
        // Follow the same branch through +/-180 even with slight steering drift.
        remainingAngle+=Mathf.DeltaAngle(remainingAngle,target-yaw);
        return yaw+remainingAngle*weight;
    }
    static Vector3 HullOffset(StarshipEntity owner,float yaw){
        return SizePathfindingHelper.GetSizePositionOffset(owner.SizeRect,
            Quaternion.Euler(0,yaw,0)*Vector3.forward,true);
    }
    static void AlignHull(TurnAnimation a,AbstractUnitEntityView view,float previousYaw,
                          float alpha,float displayedYaw,bool forcePosition){
        // The game interpolates two already-offset view positions. Remove the
        // interpolated offsets, not the offset of the interpolated angle.
        var tick=a.owner.Movable.PreviousSimulationTick;
        var model=view.transform;
        var pos=model.position;
        var offset=HullOffset(a.owner,displayedYaw);
        if(tick.HasMotion || forcePosition){
            var current=HullOffset(a.owner,a.owner.Orientation);
            var native=tick.HasRotation
                ? Vector3.LerpUnclamped(HullOffset(a.owner,previousYaw),current,alpha)
                : current;
            pos.x+=offset.x-native.x;
            pos.z+=offset.z-native.z;
        }else{
            // Interpolate skipped the position write. Don't accumulate corrections.
            var anchor=a.owner.Position;
            pos.x=anchor.x+offset.x;
            pos.z=anchor.z+offset.z;
        }
        model.position=pos;
    }
    static void DrawSmoothTurn(AbstractUnitEntityView ___m_View,float ___m_PreviousOrientation,float __0,
                               bool ___m_ForceUpdatePosition){
        if(turnTrace!=null && ReferenceEquals(turnTrace.view,___m_View))
            SampleTurn("native",__0,___m_PreviousOrientation);
        var a=smoothTurn;
        if(a==null || !ReferenceEquals(___m_View,a.agent.Unit))return;
        bool active=master && settings.SmoothTurns && InBattle();
        if(!active || a.command==null){
            // OnEnded commits the heading before the view finishes interpolating
            // the last simulation tick. Keep the final pose through that tick.
            float final=a.owner.Orientation;
            bool canDraw=a.weight>0 && !___m_View.ForbidRotation && !___m_View.HasOverriddenRotatablePart;
            bool hold=active && canDraw && !a.agent.IsReallyMoving &&
                Mathf.Abs(Mathf.DeltaAngle(final,a.target))<0.01f &&
                a.owner.Movable.PreviousSimulationTick.HasRotation &&
                Mathf.Abs(Mathf.DeltaAngle(Mathf.LerpAngle(___m_PreviousOrientation,final,__0),final))>0.001f;
            if(!hold)smoothTurn=null;
            // Interrupted moves retain their actual heading, even without a rotation tick.
            if(canDraw){
                ___m_View.transform.rotation=Quaternion.Euler(0,final,0);
                if(hold || (!a.owner.Movable.PreviousSimulationTick.HasMotion && !___m_ForceUpdatePosition))
                    AlignHull(a,___m_View,___m_PreviousOrientation,__0,final,___m_ForceUpdatePosition);
            }
            if(turnTrace!=null)SampleTurn(hold?"hold":"release",__0);
            return;
        }
        if(a.weight<=0 || ___m_View.ForbidRotation || ___m_View.HasOverriddenRotatablePart)return;
        // Always start from simulation angles. Never feed an earlier visual correction back in.
        float yaw=a.owner.Orientation;
        if(a.owner.Movable.PreviousSimulationTick.HasRotation)
            yaw=Mathf.LerpAngle(___m_PreviousOrientation,yaw,__0);
        float weight=Mathf.Lerp(a.previous,a.weight,__0);
        float displayed=BlendTurn(yaw,a.target,ref a.remainingAngle,weight);
        ___m_View.transform.rotation=Quaternion.Euler(0,displayed,0);
        AlignHull(a,___m_View,___m_PreviousOrientation,__0,displayed,___m_ForceUpdatePosition);
        if(turnTrace!=null)SampleTurn("smooth",__0,yaw,weight:weight);
    }
}
}
