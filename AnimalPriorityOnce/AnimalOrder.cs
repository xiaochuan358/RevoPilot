using System;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using System.IO;
using System.Globalization;

namespace AnimalPriorityOnce
{
    public static class Plan
    {
        // Column-major IDs, following the in-game labels [column,row].
        private static readonly int[] First = {
            0,1,2,11,9,12,4,13,3,
            10,20,29,28,21,27,19,30,18,
            22,31,36,46,47,37
        };

        public static bool Complete(int[] ids) =>
            ids != null && ids.Length == 81 && ids.OrderBy(x=>x).SequenceEqual(Enumerable.Range(0,81));

        public static int[] Build(long[] costs)
        {
            if (costs == null || costs.Length != 81 || costs.Any(x=>x<=0))
                throw new InvalidDataException("Unexpected animal prices");
            var ids = First.Concat(Enumerable.Range(0,81).Except(First)
                .OrderBy(i=>costs[i]).ThenBy(i=>i)).ToArray();
            if (!Complete(ids) || ids.Take(4).Sum(i=>costs[i]) != 8 ||
                ids.Take(8).Sum(i=>costs[i]) != 17 || ids.Take(20).Sum(i=>costs[i]) != 56)
                throw new InvalidDataException("Unexpected early animal costs or invalid queue");
            return ids;
        }

        public static bool Matches(string[] ticket, int slot, string player)
        {
            if (ticket.Length==1 && slot>=0)
                return ticket[0]=="order-once-slot="+slot.ToString(CultureInfo.InvariantCulture);
            return ticket.Length == 4 && ticket[0]=="RI-zoo-v1" &&
                ticket[1]==slot.ToString(CultureInfo.InvariantCulture) &&
                ticket[2]==Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("RI-zoo-once|"+player)));
        }

        // Use an exclusive file rename to consume the request before changing live data.
        public static void Apply(string dir, int[] target, Func<int[]> read, Action<int,int> write)
        {
            string pending=Path.Combine(dir,"priority.pending");
            string running=Path.Combine(dir,"priority.running");
            string done=Path.Combine(dir,"priority.done");
            if (!File.Exists(pending) || File.Exists(done) || File.Exists(running)) return;
            int[] before=read();
            if (!Complete(before) || !Complete(target)) throw new InvalidDataException("Invalid order");
            File.Move(pending,running);
            using (var f = new StreamWriter(new FileStream(Path.Combine(dir,"order-before.csv"),
                FileMode.CreateNew,FileAccess.Write,FileShare.Read)))
                f.WriteLine(string.Join(",",before));
            try
            {
                for (int i=0;i<81;i++) if (before[i]!=target[i]) write(i,target[i]);
                if (!read().SequenceEqual(target)) throw new InvalidDataException("Order verification failed");
                File.WriteAllText(Path.Combine(dir,"order-after.csv"),string.Join(",",target));
                File.Move(running,done);
            }
            catch
            {
                for (int i=0;i<81;i++) write(i,before[i]);
                if (!read().SequenceEqual(before)) throw new InvalidDataException("Rollback failed");
                throw;
            }
        }
    }
}
