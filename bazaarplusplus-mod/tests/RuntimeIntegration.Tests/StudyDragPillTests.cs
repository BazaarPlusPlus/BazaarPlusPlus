using System.Reflection;
using System.Runtime.CompilerServices;
using BazaarPlusPlus.Mobile.FullRunReplay;
using UnityEngine;
using Xunit;

namespace RuntimeIntegration.Tests;

public class StudyDragPillTests
{
    [Fact]
    public void DestroyedRootStopsHideAndSyncBeforeNativeAccess()
    {
        // Keep a managed wrapper after the platform reports its native object gone.
        var pill = (StudyDragPill)RuntimeHelpers.GetUninitializedObject(typeof(StudyDragPill));
        var root = (RectTransform)RuntimeHelpers.GetUninitializedObject(typeof(RectTransform));
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(StudyDragPill).GetField("root", fields)!.SetValue(pill, root);
        var rejected = 0;
        bool Alive(UnityEngine.Object? value)
        {
            if (!ReferenceEquals(value, root))
                return true;
            rejected++;
            return false;
        }
        typeof(StudyDragPill)
            .GetField("isAlive", fields)!
            .SetValue(pill, (Func<UnityEngine.Object?, bool>)Alive);

        pill.Hide();
        Assert.Equal(1, rejected);
        pill.Sync(null);
        Assert.Equal(2, rejected);
    }
}
