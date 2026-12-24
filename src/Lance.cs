using System.Runtime.CompilerServices;
using HarmonyLib;
using Kingmaker.Controllers.Projectiles;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.View;
using UnityEngine;

namespace LargeShipGridFix {
public static partial class Grid {
    // Rays can be pooled and several can share a projectile. Keep the point
    // only as long as that shot exists, independently of the movement grid.
    sealed class LanceEndpoint {
        public StarshipEntity target;
        public Vector3 point;
        public bool sampled, frozen;
        public int traceId;
    }
    static readonly ConditionalWeakTable<Projectile,LanceEndpoint> lancePoints=new ConditionalWeakTable<Projectile,LanceEndpoint>();
    static int lanceTraceId;
    static void InstallLances(Harmony h){
        h.Patch(AccessTools.Method(typeof(RayView),"Initialize",new[]{typeof(Projectile)}),postfix:Hook(nameof(StartLance)));
        h.Patch(AccessTools.PropertyGetter(typeof(RayView),"TargetPoint"),
            prefix:Hook(nameof(HoldLance)),postfix:Hook(nameof(RecordLance)));
    }
    static void StartLance(Projectile __0){
        if(!master || !settings.FixLanceBeams || !InBattle() || __0?.Ability?.StarshipWeapon?.IsFocusedEnergyWeapon!=true ||
           !(__0.Target?.Entity is StarshipEntity target) || target.IsDisposed || lancePoints.TryGetValue(__0,out _))return;
        // A lethal hit can precede the first rendered sample. Use the same
        // ship-relative fallback as GetTargetPointForStarship in that case.
        var beam=new LanceEndpoint{target=target,point=target.Position+Vector3.up,traceId=++lanceTraceId};
        lancePoints.Add(__0,beam);
        if(settings.TurnDiagnostics)Log($"Lance #{beam.traceId} initialized fallback={beam.point.ToString("F3")}");
    }
    static bool HoldLance(Projectile ___m_Projectile,ref Vector3 __result,out LanceEndpoint __state){
        __state=null;
        if(!master || !settings.FixLanceBeams || ___m_Projectile==null ||
           !lancePoints.TryGetValue(___m_Projectile,out var beam))return true;
        if(!beam.frozen){
            var target=beam.target;
            var current=___m_Projectile.Target?.Entity;
            if(current!=null && !ReferenceEquals(current,target)){
                lancePoints.Remove(___m_Projectile);
                return true;
            }
            string reason=current==null ? "lost target" : target.IsDisposed ? "disposed" :
                target.LifeState.MarkedForDeath ? "marked for death" : target.LifeState.IsDead ? "dead" :
                !target.IsInGame ? "removed" : !target.View ? "lost view" : null;
            if(reason==null){
                __state=beam;
                return true;
            }
            beam.frozen=true;
            if(settings.TurnDiagnostics)Log($"Lance #{beam.traceId} held={beam.point.ToString("F3")} sampled={beam.sampled} reason={reason}");
        }
        __result=beam.point;
        return false;
    }
    static void RecordLance(LanceEndpoint __state,Vector3 __result){
        // Let the game choose shield and hull hit points while the target lives.
        if(__state==null || float.IsNaN(__result.sqrMagnitude) || float.IsInfinity(__result.sqrMagnitude))return;
        __state.point=__result;
        if(!__state.sampled && settings.TurnDiagnostics)Log($"Lance #{__state.traceId} first endpoint={__result.ToString("F3")}");
        __state.sampled=true;
    }
}
}
