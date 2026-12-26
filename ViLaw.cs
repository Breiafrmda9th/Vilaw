using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;

// Police arrest unarmed suspects and only shoot when guns come out. NPCs get wanted too
public class ViLaw : Script
{
    private readonly Vector3 station = new Vector3(428f, -984f, 30.7f);
    private readonly List<Ped> cops = new List<Ped>();
    private Ped suspect;            // wanted NPC
    private Blip suspectBlip;
    private bool suspectArmed;
    private int gunUntil, cuffing, npcCuffing, npcEnds, nextCall, nextScan;

    public ViLaw()
    {
        Tick += OnTick;
        Aborted += (s, e) => { Ignore(false); EndCase(); ReleaseCops(); };
        Interval = 250;
    }

    private void OnTick(object sender, EventArgs e)
    {
        Ped me = Game.Player.Character;
        if (me == null || !me.Exists() || me.IsDead) { Ignore(false); cuffing = 0; return; }
        cops.RemoveAll(c => !c.Exists() || c.IsDead);

        if (Game.Player.WantedLevel > 0) PlayerWanted(me);
        else
        {
            Ignore(false);
            cuffing = 0;
            gunUntil = 0;
            NpcWanted(me);
        }
    }

    private void PlayerWanted(Ped me)
    {
        EndCase();
        // A gun out, a shot fired, or 3+ stars is serious. Stays serious for 20 seconds
        if (Armed(me) || Shooting(me) || Game.Player.WantedLevel >= 3) gunUntil = Game.GameTime + 20000;

        if (Game.GameTime < gunUntil)
        {
            Ignore(false);
            cuffing = 0;
            foreach (Ped c in cops) Shoot(c, me);
            return;
        }

        Ignore(true);   // the game's police hold fire, ours move in
        GetCops(me);
        bool close = false;
        foreach (Ped c in cops)
        {
            Approach(c, me);
            if (c.Position.DistanceTo(me.Position) < 3.5f) close = true;
        }

        // Stand still with a cop on you to give up. Run or fight to stay free
        if (!close || me.IsInVehicle() || me.Velocity.Length() > 1f) { cuffing = 0; return; }
        cuffing += Interval;
        Say("Police: don't move! " + (4 - cuffing / 1000));
        if (cuffing >= 4000) Bust(me);
    }

    private void Bust(Ped me)
    {
        cuffing = 0;
        Function.Call(Hash.TASK_HANDS_UP, me.Handle, 2500, -1, -1, true);
        Wait(1500);
        GTA.UI.Screen.FadeOut(800);
        Wait(1200);
        int fine = Math.Min(Game.Player.Money, 1500);
        Game.Player.Money -= fine;
        Game.Player.WantedLevel = 0;
        Ignore(false);
        ReleaseCops();
        me.Task.ClearAllImmediately();
        me.Position = station;
        Wait(500);
        GTA.UI.Screen.FadeIn(800);
        Say("Arrested. Fine: $" + fine);
    }

    // Watches for one NPC crime at a time: shooting or fighting
    private void NpcWanted(Ped me)
    {
        if (suspect == null)
        {
            if (Game.GameTime < nextScan) return;
            nextScan = Game.GameTime + 1000;
            foreach (Ped p in World.GetNearbyPeds(me, 45f))
            {
                if (!p.Exists() || p.IsDead || !p.IsHuman || IsCop(p)) continue;
                bool shots = Shooting(p);
                if (!shots && !Function.Call<bool>(Hash.IS_PED_IN_MELEE_COMBAT, p.Handle)) continue;

                suspect = p;
                suspectArmed = shots;
                suspectBlip = p.AddBlip();
                suspectBlip.Color = BlipColor.Red;
                npcEnds = Game.GameTime + 60000;
                npcCuffing = 0;
                Say(shots ? "Police: shots fired, suspect wanted" : "Police: suspect wanted for assault");
                break;
            }
            return;
        }

        if (!suspect.Exists() || suspect.IsDead || Game.GameTime > npcEnds ||
            suspect.Position.DistanceTo(me.Position) > 120f) { EndCase(); return; }

        if (Armed(suspect) || Shooting(suspect)) suspectArmed = true;
        GetCops(suspect);

        bool close = false;
        foreach (Ped c in cops)
        {
            if (suspectArmed) { Shoot(c, suspect); continue; }
            Approach(c, suspect);
            if (c.Position.DistanceTo(suspect.Position) < 3f) close = true;
        }

        if (!close) return;
        if (npcCuffing == 0) Function.Call(Hash.TASK_HANDS_UP, suspect.Handle, 8000, -1, -1, true);
        npcCuffing += Interval;
        if (npcCuffing < 6000) return;

        Say("Suspect arrested");
        if (!suspect.IsPersistent) suspect.Delete();
        EndCase();
    }

    // Uses cops already nearby. Calls a patrol car if there are none
    private void GetCops(Ped target)
    {
        foreach (Ped p in World.GetNearbyPeds(target, 50f))
            if (cops.Count < 2 && p.Exists() && !p.IsDead && !p.IsInVehicle() && IsCop(p) && !cops.Contains(p))
                cops.Add(p);

        if (cops.Count > 0 || Game.GameTime < nextCall) return;
        nextCall = Game.GameTime + 30000;

        var car = new Model("police");
        var officer = new Model("s_m_y_cop_01");
        if (!car.Request(1500) || !officer.Request(1500)) return;
        Vehicle v = World.CreateVehicle(car, World.GetNextPositionOnStreet(target.Position.Around(40f), true));
        if (v == null) return;
        Function.Call(Hash.SET_VEHICLE_SIREN, v.Handle, true);

        for (int i = 0; i < 2; i++)
        {
            Ped c = v.CreatePedOnSeat(i == 0 ? VehicleSeat.Driver : VehicleSeat.Passenger, officer);
            if (c == null) continue;
            c.Weapons.Give(WeaponHash.Pistol, 90, false, true);
            cops.Add(c);
        }
        v.MarkAsNoLongerNeeded();
        car.MarkAsNoLongerNeeded();
        officer.MarkAsNoLongerNeeded();
    }

    private static void Approach(Ped cop, Ped target)
    {
        Function.Call(Hash.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS, cop.Handle, true);
        if (cop.Position.DistanceTo(target.Position) < 3f)
        {
            Function.Call(Hash.TASK_AIM_GUN_AT_ENTITY, cop.Handle, target.Handle, 1000, false);
            return;
        }
        // Only give the order again if the last one has ended
        if (cop.IsStopped)
            Function.Call(Hash.TASK_GO_TO_ENTITY, cop.Handle, target.Handle, -1, 2f, 3f, 1073741824, 0);
    }

    private static void Shoot(Ped cop, Ped target)
    {
        if (cop.IsInCombat) return;
        Function.Call(Hash.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS, cop.Handle, false);
        Function.Call(Hash.TASK_COMBAT_PED, cop.Handle, target.Handle, 0, 16);
    }

    private static bool IsCop(Ped p) { return Function.Call<int>(Hash.GET_PED_TYPE, p.Handle) == 6; }

    private static bool Armed(Ped p) { return Function.Call<bool>(Hash.IS_PED_ARMED, p.Handle, 4); }

    private static bool Shooting(Ped p) { return Function.Call<bool>(Hash.IS_PED_SHOOTING, p.Handle); }

    private static void Ignore(bool on)
    {
        Function.Call(Hash.SET_POLICE_IGNORE_PLAYER, Game.Player.Handle, on);
    }

    private void ReleaseCops()
    {
        foreach (Ped c in cops)
            if (c.Exists())
            {
                Function.Call(Hash.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS, c.Handle, false);
                c.MarkAsNoLongerNeeded();
            }
        cops.Clear();
    }

    private void EndCase()
    {
        if (suspectBlip != null) suspectBlip.Delete();
        suspectBlip = null;
        if (suspect != null) ReleaseCops();
        suspect = null;
    }

    private static void Say(string text) { GTA.UI.Screen.ShowSubtitle(text, 1500); }
}
