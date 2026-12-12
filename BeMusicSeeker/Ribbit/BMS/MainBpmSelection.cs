using System;
using System.Collections.Generic;
using System.Linq;

namespace Ribbit.BMS;

/// <summary>BPMごとの打鍵数を集め、詳細解析と同じJava HashMapの順で最多のBPMを選びます。</summary>
internal sealed class MainBpmSelection
{
    private readonly Dictionary<double, int> noteCounts = [];
    private readonly List<double> insertionOrder = [];

    /// <summary>時系列順に現れたBPMと打鍵数を登録します。打鍵のないBPMも走査順に影響します。</summary>
    internal void Add(double bpm, int count)
    {
        if (!noteCounts.TryGetValue(bpm, out int total))
        {
            insertionOrder.Add(bpm);
        }

        noteCounts[bpm] = total + count;
    }

    /// <summary>最多のBPMを返します。打鍵がないときは用途ごとに指定した値を返します。</summary>
    internal double SelectMainBpmInJavaHashMapOrder(double withoutNotes = 0.0)
    {
        int capacity = 16;
        int threshold = 12;
        while (noteCounts.Count > threshold)
        {
            capacity *= 2;
            threshold = (int)(capacity * 0.75);
        }

        double result = withoutNotes;
        int maxCount = 0;
        foreach (double bpm in insertionOrder.OrderBy(bpm => JavaHashMapBucket(bpm, capacity)))
        {
            int count = noteCounts[bpm];
            if (count > maxCount)
            {
                maxCount = count;
                result = bpm;
            }
        }

        return result;
    }

    private static int JavaHashMapBucket(double value, int capacity)
    {
        long bits = BitConverter.DoubleToInt64Bits(value);
        int hash = unchecked((int)(bits ^ ((long)((ulong)bits >> 32))));
        hash ^= (int)((uint)hash >> 16);
        return hash & (capacity - 1);
    }
}
