using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Kingmaker;
using Kingmaker.Blueprints.Root;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Networking;
using Kingmaker.Pathfinding;
using Kingmaker.PubSubSystem;
using Kingmaker.PubSubSystem.Core;
using Kingmaker.UI.MVVM.VM.ShipCustomization.Posts;
using Kingmaker.UI.MVVM.View.ShipCustomization.ShipPosts;
using Kingmaker.UnitLogic.Abilities.Blueprints;
using UnityEngine;
using Warhammer.SpaceCombat.StarshipLogic.Posts;
using Strafe=Warhammer.SpaceCombat.StarshipLogic.Abilities.AbilityCustomStarshipStrafe;
using Jump=Kingmaker.UnitLogic.Mechanics.Actions.AbilityCustomStarshipShallowJump;
using Tip=Kingmaker.Code.UI.MVVM.VM.Tooltip.Templates.TooltipTemplateShipAbility;
using CombatTip=Kingmaker.Code.UI.MVVM.VM.Tooltip.Templates.TooltipTemplateAbility;

namespace LargeShipGridFix {
public static partial class Grid {
    // Snapshot once at load. Only the saved preference changes while running.
    static bool rangeModule;
    const string strafeId="8323db6e983045d2a2c80f0d5f4d5bad",jumpId="7d8ee3171aa24be28e9719fbc409a774";
    static bool RangeActive()=>rangeModule && master && (PhotonManager.Lobby==null || !PhotonManager.Lobby.IsPlaying);
    static string Bonus(string id)=>id==strafeId?"Strafe +1 cell (up to 3)":"Shallow Jump +2 cells";
    static bool RangeId(string id)=>id==strafeId || id==jumpId;
    static Post RangePost(StarshipEntity ship,string id){
        if(!RangeActive() || ship==null || ship.IsDisposed || ship!=Game.Instance?.Player?.PlayerShip)return null;
        var type=id==strafeId?PostType.MasterHelmsman:PostType.WarpGuide;
        return ship.Hull?.Posts?.FirstOrDefault(p=>p.PostType==type);
    }
    // Vanilla attunement and ability use are both keyed by the officer blueprint.
    static string RangeKey(Post post,string id)=>"LargeShipGridFix.Range.v1."+post.CurrentUnit.Blueprint.AssetGuid+"."+id;
    static bool OwnsRange(Post post,string id)=>post?.CurrentUnit!=null &&
        Game.Instance.Player.Settings.List.TryGetValue(RangeKey(post,id),out var value) && value is bool owned && owned;
    static bool HasRange(StarshipEntity ship,string id,object component=null){
        var post=RangePost(ship,id);
        return OwnsRange(post,id) && post.CurrentAbilities().Any(a=>a.Blueprint.AssetGuid==id &&
            (component==null || a.Blueprint.ComponentsArray.Any(c=>ReferenceEquals(c,component))));
    }
    static bool CanUpgrade(Post post,BlueprintAbility ability){
        return ability!=null && RangeId(ability.AssetGuid) && post?.CurrentUnit!=null &&
            ReferenceEquals(RangePost(post.Ship,ability.AssetGuid),post) && post.IsAlreadyAttuned(ability) &&
            post.UnlockedAbilities().Any(a=>a.Blueprint==ability);
    }
    static void InstallRangeUpgrades(Harmony h){
        h.Patch(AccessTools.Method(typeof(PostAbilityVM),"UpdateParameters"),postfix:Hook(nameof(RangeOffer)));
        h.Patch(AccessTools.Method(typeof(PostAbilityDetailedBaseView),"SetupAttuneBlock"),postfix:Hook(nameof(RangeLabel)));
        h.Patch(AccessTools.Method(typeof(Post),"TryAttuneAbility"),prefix:Hook(nameof(BuyRange)),transpiler:Hook(nameof(TestGrantIL)));
        h.Patch(AccessTools.Method(typeof(Strafe),"GetCustomPath"),transpiler:Hook(nameof(NativeStrafeIL)));
        h.Patch(AccessTools.Constructor(typeof(Tip),new[]{typeof(BlueprintAbility),typeof(Kingmaker.Blueprints.Items.BlueprintItem)}),
            postfix:Hook(nameof(RangeTooltip)));
        // The combat hotbar populates both descriptions during Prepare, after construction.
        h.Patch(AccessTools.Method(typeof(CombatTip),"FillAbilityDataInfo",new[]{typeof(Kingmaker.UnitLogic.Abilities.AbilityData)}),
            postfix:Hook(nameof(CombatJumpTooltip)));
        Log("Second manoeuvre upgrades active (Strafe and Shallow Jump).");
    }
    // The existing UI queues the usual Attune command with the current ability.
    // Reuse its eligibility indicators and command refresh without swapping blueprints.
    static void RangeOffer(PostAbilityVM __instance,Post ___m_Post){
        var ability=__instance.Ability;
        if(!CanUpgrade(___m_Post,ability) || OwnsRange(___m_Post,ability.AssetGuid))return;
        __instance.AttuneAbility=ability;
        __instance.IsAlreadyAttuned=false;
        __instance.TooltipTemplateAttunedAbility=new Tip(ability);
    }
    static void RangeLabel(PostAbilityDetailedBaseView __instance,TMPro.TextMeshProUGUI ___m_AttuneName,
                           TMPro.TextMeshProUGUI ___m_AbilityName){
        if(!RangeActive())return;
        var vm=(PostAbilityVM)AccessTools.Property(__instance.GetType(),"ViewModel").GetValue(__instance);
        if(vm?.Ability==null || !RangeId(vm.Ability.AssetGuid))return;
        string id=vm.Ability.AssetGuid;
        if(vm.AttuneAbility==vm.Ability)___m_AttuneName.text=Bonus(id);
        else if(HasRange(Game.Instance.Player.PlayerShip,id))___m_AbilityName.text=Bonus(id);
    }
    static string JumpTooltip(string description){
        if(string.IsNullOrEmpty(description))return description;
        // The localized range is an indented label followed by a colon (full-width
        // in Chinese and Japanese). Leave the indent percentage and damage alone.
        return System.Text.RegularExpressions.Regex.Replace(description,
            @"(<indent=[^>]+>[^<>\r\n:：]+[:：]\s*)5(?!\d)(?=[^<>\r\n]*</indent>)","${1}7");
    }
    static void RangeTooltip(BlueprintAbility __0,ref string ___m_ShortDescriptionText,ref string ___m_LongDescriptionText){
        if(__0==null || !RangeId(__0.AssetGuid) || !HasRange(Game.Instance?.Player?.PlayerShip,__0.AssetGuid))return;
        if(__0.AssetGuid==jumpId){
            ___m_ShortDescriptionText=JumpTooltip(___m_ShortDescriptionText);
            ___m_LongDescriptionText=JumpTooltip(___m_LongDescriptionText);
            return;
        }
        string text="\n\nSecond attunement: "+Bonus(__0.AssetGuid);
        ___m_ShortDescriptionText+=text;
        ___m_LongDescriptionText+=text;
    }
    static void CombatJumpTooltip(Kingmaker.UnitLogic.Abilities.AbilityData __0,
                                  ref string ___m_ShortDescriptionText,ref string ___m_LongDescriptionText){
        if(__0?.Blueprint?.AssetGuid!=jumpId || !(__0.Caster is StarshipEntity ship) || !HasRange(ship,jumpId))return;
        ___m_ShortDescriptionText=JumpTooltip(___m_ShortDescriptionText);
        ___m_LongDescriptionText=JumpTooltip(___m_LongDescriptionText);
    }
    static bool BuyRange(Post __instance,BlueprintAbility __0,ref bool __result){
        if(!RangeActive() || __0==null || !RangeId(__0.AssetGuid) || __instance.Ship!=Game.Instance?.Player?.PlayerShip)return true;
        __result=false;
        if(InBattle() || !CanUpgrade(__instance,__0) || OwnsRange(__instance,__0.AssetGuid) ||
           !__instance.IsAbilityUsed(__0) || !__instance.IsEnoughScrapToAttune() || !__instance.ShipHasFullHealth())return false;
        string key=RangeKey(__instance,__0.AssetGuid);
        int cost=BlueprintWarhammerRoot.Instance.BlueprintScrapRoot.ScrapToAttunePostAbility;
        Game.Instance.Player.Scrap.Spend(cost);
        Game.Instance.Player.Settings.List[key]=true;
        __result=true;
        Log("Attuned "+Bonus(__0.AssetGuid)+" for "+cost+" scrap.");
        EventBus.RaiseEvent<IOnNewUnitOnPostHandler>(h=>h.HandleNewUnit());
        return false;
    }

    static bool testsOpen;
    static string rangeMessage;
    static void RangeTestOptions(){
        testsOpen=GUILayout.Toggle(testsOpen,"Show manoeuvre upgrade tests");
        if(!testsOpen)return;
        if(!RangeActive() || InBattle() || Game.Instance?.Player?.PlayerShip==null){
            GUILayout.Label("Load a single-player save outside space combat with the mod enabled.");
            return;
        }
        GUILayout.Label("Changes this save for the assigned officer. Unlock counts as use. Grant gives both upgrades free.");
        RangeTestRow(strafeId);
        RangeTestRow(jumpId);
        if(!string.IsNullOrEmpty(rangeMessage))GUILayout.Label(rangeMessage);
    }
    static void RangeTestRow(string id){
        var post=RangePost(Game.Instance.Player.PlayerShip,id);
        string name=id==strafeId?"Strafe":"Shallow Jump";
        var expertise=post?.CurrentUnit==null?null:post.UnitExpertises(post.CurrentUnit)?.FirstOrDefault(e=>e.ChangedPostAbility?.AssetGuid==id);
        if(expertise==null){GUILayout.Label(name+" requires an officer with the matching expertise.");return;}
        var first=expertise.DefaultPostAbility;
        var second=expertise.ChangedPostAbility;
        bool attuned=post.IsAlreadyAttuned(second);
        var current=attuned?second:first;
        if(!post.UnlockedAbilities().Any(a=>a.Blueprint==current)){GUILayout.Label(name+" is unavailable on this ship.");return;}
        bool owned=attuned && OwnsRange(post,id);
        bool used=post.IsAbilityUsed(current);
        GUILayout.Label(name+" — "+post.CurrentUnit.CharacterName+" — "+(owned?"both upgrades":attuned?"first upgrade":"no upgrades"));
        if(owned)return;
        GUILayout.BeginHorizontal();
        try{
            if(used)GUILayout.Label("Use requirement met");
            else if(GUILayout.Button("Unlock "+(attuned?"second":"first")+" purchase")){
                post.UnitUseAbilityFirstTime(current);
                RefreshRange(post,name+" marked as used. Normal price and repair requirements apply.");
            }
            if(GUILayout.Button("Grant both upgrades")){
                if(!attuned){
                    post.UnitUseAbilityFirstTime(first);
                    testPost=post;testAbility=first;
                    try{post.TryAttuneAbility(first);}
                    finally{testPost=null;testAbility=null;}
                }
                if(!post.IsAlreadyAttuned(second)){rangeMessage="First upgrade unavailable.";return;}
                post.UnitUseAbilityFirstTime(second);
                Game.Instance.Player.Settings.List[RangeKey(post,id)]=true;
                RefreshRange(post,"Granted both "+name+" upgrades without spending scrap.");
            }
        }finally{GUILayout.EndHorizontal();}
    }
    static void RefreshRange(Post post,string message){
        rangeMessage=message;
        Log(message);
        EventBus.RaiseEvent<IOnPostAbilityChangeHandler>(h=>h.HandlePostAbilityChange((int)post.PostType));
    }
    // Keep the game's ability grant, source and officer tracking. Only the exact
    // synchronous troubleshooting request can bypass payment and full hull.
    static Post testPost;
    static BlueprintAbility testAbility;
    public static bool FreeTestGrant(Post post,BlueprintAbility ability)=>testPost!=null &&
        ReferenceEquals(post,testPost) && ReferenceEquals(testAbility,ability);
    static IEnumerable<CodeInstruction> TestGrantIL(IEnumerable<CodeInstruction> instructions,ILGenerator generator){
        var code=new List<CodeInstruction>(instructions);
        int check=code.FindIndex(op=>op.operand is MethodInfo m && m.Name=="IsEnoughScrapToAttune")-1;
        int spend=code.FindIndex(op=>op.operand is MethodInfo m && m.Name=="Spend");
        if(check<0 || code[check].opcode!=OpCodes.Ldarg_0 || spend<=check || code[spend+1].opcode!=OpCodes.Ldloc_1)
            throw new InvalidOperationException("Post attunement flow changed");
        var done=generator.DefineLabel();
        code[spend+1].labels.Add(done);
        var start=new CodeInstruction(OpCodes.Ldarg_0);
        start.labels.AddRange(code[check].labels);code[check].labels.Clear();
        code.InsertRange(check,new[]{start,new CodeInstruction(OpCodes.Ldarg_1),CallMove(nameof(FreeTestGrant)),
            new CodeInstruction(OpCodes.Brtrue,done)});
        return code;
    }
    public static int StrafeLimit(int length,Strafe ability,StarshipEntity ship)=>
        HasRange(ship,strafeId,ability)?length+1:length;
    static IEnumerable<CodeInstruction> NativeStrafeIL(IEnumerable<CodeInstruction> instructions){
        var code=new List<CodeInstruction>(instructions);
        int lines=0;
        for(int i=0;i<code.Count;i++){
            yield return code[i];
            if(code[i].opcode==OpCodes.Ldc_I4_2 && i+2<code.Count && code[i+2].operand is MethodInfo m &&
               m.Name.Contains("g__AddLine")){
                lines++;
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return CallMove(nameof(StrafeLimit));
            }
        }
        if(lines!=2)throw new InvalidOperationException("Strafe line lengths changed");
    }
    // A three-cell collision must rebound to the previous cell, not a half cell.
    public static Vector3 StrafeRebound(Vector3 start,Vector3 end,float fraction,Strafe ability,StarshipEntity ship){
        if(HasRange(ship,strafeId,ability)){
            var delta=end-start;
            int steps=Mathf.RoundToInt(Mathf.Max(Mathf.Abs(delta.x),Mathf.Abs(delta.z))/GraphParamsMechanicsCache.GridCellSize);
            if(steps>0)fraction=(steps-1f)/steps;
        }
        return Vector3.Lerp(start,end,fraction);
    }
    // The vanilla stride can be several tiles (e.g. 2x2). Preserve the
    // original landing distance, then add a bonus in cells, not hull widths.
    public static int RangeStride(int stride,Jump ability,StarshipEntity ship)=>
        HasRange(ship,jumpId,ability)?1:stride;
    public static int JumpRange(int adjusted,Jump ability,StarshipEntity ship,Vector3 direction){
        if(!HasRange(ship,jumpId,ability))return adjusted;
        // Vanilla diagonal rounding maps a range of 5 to 4, and 7 to 5.
        int extra=Kingmaker.Pathfinding.CustomGraphHelper.GuessDirection(direction)>=4?1:2;
        return adjusted*JumpStep(ship.SizeRect.Width,ship)+extra;
    }
}
}
