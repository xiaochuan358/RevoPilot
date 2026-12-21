using System;
using System.IO;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using BepInEx.Logging;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace AnimalPriorityOnce
{
    [BepInPlugin("local.revolution.animalpriorityonce", "AnimalPriorityOnce", "1.0.1")]
    public sealed class Plugin : BasePlugin
    {
        internal static string Dir;
        internal static ManualLogSource Logger;
        public override void Load()
        {
            Dir=Path.GetDirectoryName(typeof(Plugin).Assembly.Location);
            if (string.IsNullOrEmpty(Dir)) Dir=Path.Combine(Paths.PluginPath,"AnimalPriorityOnce");
            if (!File.Exists(Path.Combine(Dir,"priority.pending")) ||
                File.Exists(Path.Combine(Dir,"priority.done")) ||
                File.Exists(Path.Combine(Dir,"priority.running"))) return;
            Logger=Log;
            ClassInjector.RegisterTypeInIl2Cpp<OrderJob>();
            AddComponent<OrderJob>();
        }
    }

    public sealed class OrderJob : MonoBehaviour
    {
        public OrderJob(IntPtr ptr) : base(ptr) { }
        private float next, deadline;
        private int ready;
        private bool finished;
        private string[] ticket;
        private void Finish(string message)
        {
            finished=true;
            enabled=false;
            Plugin.Logger.LogInfo(message);
        }

        private void Update()
        {
            if (finished || Time.unscaledTime < next) return;
            next=Time.unscaledTime+0.5f;
            if (deadline==0) deadline=Time.unscaledTime+180f;
            if (Time.unscaledTime>deadline) { Finish("Matching save or enabled list not ready. No edits."); return; }
            try
            {
                ticket ??= File.ReadAllLines(Path.Combine(Plugin.Dir,"priority.pending"));
                var d=GameController.data;
                var a=GameController.Automation;
                if (d==null || a==null || !Plan.Matches(ticket,d.saveId,d.playerId)
                    || !a.HasAutoAnimals || a.animals==null || a.animalsOrder==null ||
                    a.animals.Count!=81 || a.animalsOrder.Count!=81 || Const.CONFIG_ETR_ANIMAL==null)
                { ready=0; return; }
                if (++ready < 5) return;
                var board=Const.CONFIG_ETR_ANIMAL;
                if (board.Count!=81) throw new InvalidDataException("Unrecognized board");
                var costs=new long[81];
                var selected=new int[81];
                for (int i=0;i<81;i++)
                {
                    var animal=board[i];
                    if (animal.axis.x!=i/9+1 || animal.axis.y!=i%9+1)
                        throw new InvalidDataException("Unrecognized coordinates");
                    costs[i]=animal.cost;
                    selected[i]=a.animals[i];
                }
                if (!Plan.Complete(selected)) throw new InvalidDataException("Unexpected enabled animals");
                int[] Read()
                {
                    var order=GameController.Automation.animalsOrder;
                    var copy=new int[order.Count];
                    for(int i=0;i<copy.Length;i++) copy[i]=order[i];
                    return copy;
                }
                var live=a.animalsOrder;
                var target=Plan.Build(costs);
                Plan.Apply(Plugin.Dir,target,Read,(i,id)=>live[i]=id);
                Finish("Animal order applied and verified. Job disabled.");
            }
            catch(Exception ex)
            {
                if(ready==0 && !File.Exists(Path.Combine(Plugin.Dir,"priority.running"))
                   && !(ex is IOException)) return;
                Finish("Animal order stopped: "+ex.Message);
            }
        }
    }
}
