using System.Diagnostics;
using BazaarPlusPlus.Android.GameInterop.HeroPortraits;
using BazaarPlusPlus.Game.HeroPortraits;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.HeroPortraits.Composition;
using BazaarPlusPlus.Infrastructure.Logging;
using Il2CppSkinEdit;
using Il2CppSpine;
using Il2CppSpine.Unity;
using UnityEngine;

namespace BazaarPlusPlus.Android.Game.HeroPortraits;

// Unity resource capture stays on the main thread. Only detached numeric data goes to the worker.
internal sealed class AndroidPortraitPreparation
{
    internal sealed record Prepared(
        SkeletonAnimation Source,
        PortraitComposition Composition,
        Rect Opening,
        PortraitBreakoutPlan Breakout
    );

    private sealed record CachedBreakout(
        Sprite Sprite,
        int Asset,
        string Variant,
        PortraitComposition Fit,
        PortraitFrameGeometry Frame,
        PortraitBreakoutPlan Plan
    );

    private readonly PortraitIndex<CachedBreakout> _breakoutMemory = new(entry =>
        PortraitObject.Alive(entry.Sprite)
    );
    private readonly SemaphoreSlim _breakoutGate = new(1, 1);
    private readonly PortraitBreakoutCache _breakoutDisk;

    private sealed record Cached(
        Sprite Sprite,
        int SkeletonAsset,
        string Variant,
        string SkinKey,
        PortraitComposition? Fit
    );

    private readonly PortraitIndex<Cached> _memory = new(entry =>
        PortraitObject.Alive(entry.Sprite)
    );
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly PortraitCompositionCache _disk;
    private readonly PortraitResourceCache _resources;

    internal AndroidPortraitPreparation(string directory)
    {
        _disk = new PortraitCompositionCache(directory);
        _resources = new PortraitResourceCache(directory);
        _breakoutDisk = new PortraitBreakoutCache(directory);
    }

    internal void Prune()
    {
        _memory.Prune();
        _breakoutMemory.Prune();
    }

    internal void Clear()
    {
        _memory.Clear();
        _breakoutMemory.Clear();
    }

    private static string SkinKey(AndroidHeroPortraitSkin skin) =>
        skin.CharacterPrefab?.RuntimeKey?.ToString() + "|" + skin.IdleAnimation;

    internal bool HasPreparedCandidate(Sprite sprite, AndroidHeroPortraitSkin skin)
    {
        if (
            _memory.TryGet(sprite.GetInstanceID(), out var memory)
            && memory.SkinKey == SkinKey(skin)
        )
            return memory.Fit != null;
        var key = AndroidPortraitResourceIdentity.Capture(skin, sprite);
        var indexed = key != null && _resources.TryGet(key, out _);
        Report(
            sprite.name,
            indexed ? "indexed_candidate"
                : key == null ? "resource_key_unavailable"
                : "not_indexed"
        );
        return indexed;
    }

    internal async Task<Prepared?> PrepareAsync(
        SpriteRenderer portrait,
        AndroidHeroPortraitSkin skin,
        GameObject prefab,
        CancellationToken cancellation,
        Action? cacheMiss
    )
    {
        var sprite = portrait.sprite;
        var source = FindSource(prefab);
        PortraitCapturedImages? images = null;
        var opening = default(Rect);
        var result = await PortraitPreparationSequence.RunAsync(
            () =>
                MatchAsync(
                    sprite,
                    source,
                    skin,
                    skin.IdleAnimation,
                    cancellation,
                    cacheMiss,
                    captured => images = captured
                ),
            () =>
            {
                opening = AndroidPortraitFrameMask.ReadOpening(portrait);
                return AndroidPortraitFrameMask.Normalize(opening, sprite);
            },
            (composition, frame) =>
                PrepareBreakoutAsync(
                    sprite,
                    source,
                    skin.IdleAnimation,
                    composition,
                    frame,
                    images,
                    cacheMiss,
                    cancellation
                ),
            () => CheckCurrent(portrait, sprite, prefab, cancellation)
        );
        return result is { } ready
            ? new Prepared(source, ready.Composition, opening, ready.Plan)
            : null;
    }

    private static void CheckCurrent(
        SpriteRenderer portrait,
        Sprite sprite,
        GameObject prefab,
        CancellationToken cancellation
    )
    {
        cancellation.ThrowIfCancellationRequested();
        if (
            !PortraitObject.Alive(portrait)
            || !PortraitObject.Same(portrait.sprite, sprite)
            || !PortraitObject.Alive(prefab)
        )
            throw new OperationCanceledException();
    }

    private static SkeletonAnimation FindSource(GameObject prefab)
    {
        var placement = prefab.transform.Find(ESkinPlacement.CollectionsScreen.ToString());
        if (placement == null && prefab.GetComponent<SkinEditComponent>() != null)
            throw new InvalidOperationException("The skin has no CollectionsScreen placement.");
        var source = (placement ?? prefab.transform).GetComponentInChildren<SkeletonAnimation>(
            true
        );
        if (!PortraitObject.Alive(source))
            throw new InvalidOperationException("The skin has no character SkeletonAnimation.");
        return source;
    }

    private async Task<PortraitComposition?> MatchAsync(
        Sprite sprite,
        SkeletonAnimation source,
        AndroidHeroPortraitSkin skinInfo,
        string animationName,
        CancellationToken cancellation,
        Action? cacheMiss = null,
        Action<PortraitCapturedImages>? capturedImages = null
    )
    {
        var assetId = source.skeletonDataAsset.GetInstanceID();
        var spriteName = sprite.name;
        var variant =
            $"{animationName}|{source.initialSkinName}|{source.initialFlipX}|{source.initialFlipY}";
        if (
            _memory.TryGet(sprite.GetInstanceID(), out var cached)
            && cached.SkeletonAsset == assetId
            && cached.Variant == variant
        )
        {
            if (cached.Fit == null)
                cacheMiss?.Invoke();
            return cached.Fit;
        }
        var resourceKey = AndroidPortraitResourceIdentity.Capture(skinInfo, sprite);
        var sourceSignature = AndroidPortraitResourceIdentity.Source(source, animationName);
        if (
            resourceKey != null
            && sourceSignature.Length != 0
            && _resources.TryGet(resourceKey, out var ready)
            && ready.Source == sourceSignature
            && ValidateReady(sprite, source, animationName, ready.Fit)
        )
        {
            cancellation.ThrowIfCancellationRequested();
            _memory.Set(
                sprite.GetInstanceID(),
                new Cached(sprite, assetId, variant, SkinKey(skinInfo), ready.Fit)
            );
            Report(spriteName, "resource_cache_hit", ready.Fit.Inliers);
            return ready.Fit;
        }
        await _gate.WaitAsync(cancellation);
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (!PortraitObject.Alive(sprite) || !PortraitObject.Alive(source))
                throw new OperationCanceledException();
            if (
                _memory.TryGet(sprite.GetInstanceID(), out cached)
                && cached.SkeletonAsset == assetId
                && cached.Variant == variant
            )
            {
                if (cached.Fit == null)
                    cacheMiss?.Invoke();
                return cached.Fit;
            }
            var asset = source.skeletonDataAsset;
            var data = asset.GetSkeletonData(false);
            var animation = data.FindAnimation(animationName) ?? data.FindAnimation("idle");
            if (animation == null && !string.IsNullOrEmpty(source.AnimationName))
                animation = data.FindAnimation(source.AnimationName);
            if (animation == null)
            {
                Report(spriteName, "missing_animation");
                return null;
            }
            var images = await AndroidPortraitPoseCapture.CaptureImagesAsync(
                sprite,
                source,
                cancellation
            );
            capturedImages?.Invoke(images);
            var poses = await AndroidPortraitPoseCapture.CaptureAsync(
                source,
                animation,
                Enumerable.Range(0, 16).Select(i => animation.Duration * i / 16).ToArray(),
                cancellation,
                breakout: false
            );
            var input = new PortraitCompositionInput(images.Reference, images.Pages, poses);
            Report(spriteName, "capture_completed", poses.Sum(p => p.Triangles.Length));
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            // A cold search can outlast the portrait, so keep native art visible while the worker runs.
            budget.CancelAfter(TimeSpan.FromSeconds(12));
            PortraitComposition? fit;
            var timedOut = false;
            var watch = Stopwatch.StartNew();
            try
            {
                var existing = await Task.Run(
                    () =>
                    {
                        var value = _disk.FindCached(input, budget.Token, out var key);
                        return (Fit: value, Key: key);
                    },
                    budget.Token
                );
                fit = existing.Fit;
                Report(
                    spriteName,
                    fit == null ? "disk_cache_miss" : "disk_cache_hit",
                    fit?.Inliers ?? 0
                );
                if (fit == null)
                {
                    if (resourceKey != null)
                        _resources.MarkMiss(resourceKey);
                    cacheMiss?.Invoke();
                    fit = await Task.Run(
                        () => _disk.Compute(input, existing.Key, budget.Token),
                        budget.Token
                    );
                }
                if (fit != null && resourceKey != null && sourceSignature.Length != 0)
                {
                    var saved = fit;
                    await Task.Run(
                        () => _resources.Record(resourceKey, sourceSignature, existing.Key, saved),
                        budget.Token
                    );
                }
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                fit = null;
                timedOut = true;
            }
            cancellation.ThrowIfCancellationRequested();
            Report(
                spriteName,
                timedOut ? "budget_exceeded"
                    : fit == null ? "no_reliable_match"
                    : "matched",
                fit?.Inliers ?? 0,
                watch.ElapsedMilliseconds
            );
            if (PortraitObject.Alive(sprite) && PortraitObject.Alive(source))
            {
                _memory.Set(
                    sprite.GetInstanceID(),
                    new Cached(sprite, assetId, variant, SkinKey(skinInfo), fit)
                );
            }
            return fit;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static bool ValidateReady(
        Sprite sprite,
        SkeletonAnimation source,
        string requested,
        PortraitComposition fit
    )
    {
        var data = source.skeletonDataAsset.GetSkeletonData(false);
        var animation = data.FindAnimation(requested) ?? data.FindAnimation("idle");
        if (animation == null && !string.IsNullOrEmpty(source.AnimationName))
            animation = data.FindAnimation(source.AnimationName);
        if (animation == null)
            return false;
        var sample =
            animation.Duration > 0 ? (int)MathF.Round(fit.PoseTime / animation.Duration * 16) : 0;
        if (
            sample is < 0 or > 15
            || MathF.Abs(fit.PoseTime - animation.Duration * sample / 16) > .0001f
        )
            return false;
        var skeleton = AndroidPortraitPoseCapture.CreateSkeleton(data, source);
        var state = new Il2CppSpine.AnimationState(new AnimationStateData(data));
        state.SetAnimation(0, animation, true).TrackTime = fit.PoseTime;
        state.Apply(skeleton);
        skeleton.UpdateWorldTransform(Skeleton.Physics.None);
        var pages = AndroidPortraitPoseCapture.Pages(source);
        var factor = Math.Min(1f, 256 / Math.Max(sprite.rect.width, sprite.rect.height));
        var reference = new PortraitImage(
            Math.Max(2, (int)MathF.Round(sprite.rect.width * factor)),
            Math.Max(2, (int)MathF.Round(sprite.rect.height * factor)),
            []
        );
        return PortraitCompositionMatcher.IsApplicable(
            new PortraitCompositionInput(
                reference,
                [],
                [
                    new(
                        fit.PoseTime,
                        AndroidPortraitPoseCapture.CaptureTriangles(
                            skeleton,
                            pages,
                            breakout: false
                        )
                    ),
                ]
            ),
            fit
        );
    }

    private async Task<PortraitBreakoutPlan> PrepareBreakoutAsync(
        Sprite sprite,
        SkeletonAnimation source,
        string requested,
        PortraitComposition fit,
        PortraitFrameGeometry frame,
        PortraitCapturedImages? images,
        Action? cacheMiss,
        CancellationToken cancellation
    )
    {
        var assetId = source.skeletonDataAsset.GetInstanceID();
        var spriteName = sprite.name;
        var variant =
            requested
            + "|"
            + source.initialSkinName
            + "|"
            + source.initialFlipX
            + "|"
            + source.initialFlipY;
        if (
            _breakoutMemory.TryGet(sprite.GetInstanceID(), out var cached)
            && cached.Asset == assetId
            && cached.Variant == variant
            && cached.Fit == fit
            && cached.Frame == frame
        )
            return cached.Plan;
        // Composition hits can still need this first analysis. Do not leave the game's
        // cached-setup sprite hidden while waiting for the capture/worker queue.
        cacheMiss?.Invoke();
        await _breakoutGate.WaitAsync(cancellation);
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (!PortraitObject.Alive(sprite) || !PortraitObject.Alive(source))
                throw new OperationCanceledException();
            if (
                _breakoutMemory.TryGet(sprite.GetInstanceID(), out cached)
                && cached.Asset == assetId
                && cached.Variant == variant
                && cached.Fit == fit
                && cached.Frame == frame
            )
                return cached.Plan;
            var watch = Stopwatch.StartNew();
            var data = source.skeletonDataAsset.GetSkeletonData(false);
            var animation =
                data.FindAnimation(requested)
                ?? data.FindAnimation("idle")
                ?? data.FindAnimation(source.AnimationName ?? "");
            var sampling =
                animation == null
                    ? null
                    : AndroidPortraitBreakoutSampling.Create(animation, fit.PoseTime);
            var plan = PortraitBreakoutPlan.Empty(frame);
            var diskHit = false;
            var reason = sampling == null ? "sampling_limit" : "analyzed";
            if (sampling != null)
            {
                images ??= await AndroidPortraitPoseCapture.CaptureImagesAsync(
                    sprite,
                    source,
                    cancellation
                );
                var poses = await AndroidPortraitPoseCapture.CaptureAsync(
                    source,
                    animation!,
                    sampling.Times,
                    cancellation,
                    breakout: true
                );
                if (sampling.StrictSlots.Count != 0)
                    foreach (var pose in poses)
                        for (var i = 0; i < pose.Triangles.Length; i++)
                            if (!sampling.Allows(pose.Triangles[i].Part))
                                pose.Triangles[i] = pose.Triangles[i] with
                                {
                                    BreakoutEligible = false,
                                };
                var input = new PortraitCompositionInput(images.Reference, images.Pages, poses);
                var signature = AndroidPortraitResourceIdentity.Source(source, requested);
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                budget.CancelAfter(TimeSpan.FromSeconds(4));
                try
                {
                    (plan, diskHit) = await Task.Run(
                        () =>
                            _breakoutDisk.FindOrCompute(input, fit, frame, signature, budget.Token),
                        budget.Token
                    );
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    reason = "budget_exceeded";
                }
            }
            cancellation.ThrowIfCancellationRequested();
            if (!PortraitObject.Alive(sprite) || !PortraitObject.Alive(source))
                throw new OperationCanceledException();
            _breakoutMemory.Set(
                sprite.GetInstanceID(),
                new CachedBreakout(sprite, assetId, variant, fit, frame, plan)
            );
            BppLog.DebugEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.hero_portrait.breakout"),
                () =>
                    [
                        ("sprite", spriteName),
                        ("attachments", plan.Parts.Length),
                        ("content_scale", plan.ContentScale),
                        ("content_offset_y", plan.ContentY),
                        (
                            "exterior_pixels",
                            Enumerable.Range(0, plan.Runs.Length / 2).Sum(i => plan.Runs[i * 2 + 1])
                        ),
                        ("disk_cached", diskHit),
                        ("sample_count", sampling?.Times.Length ?? 0),
                        ("strict_slots", sampling?.StrictSlots.Count ?? 0),
                        ("reason", reason),
                        ("elapsed_ms", watch.ElapsedMilliseconds),
                    ]
            );
            return plan;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var plan = PortraitBreakoutPlan.Empty(frame);
            if (PortraitObject.Alive(sprite) && PortraitObject.Alive(source))
            {
                _breakoutMemory.Set(
                    sprite.GetInstanceID(),
                    new CachedBreakout(sprite, assetId, variant, fit, frame, plan)
                );
            }
            BppLog.DebugEvent(
                new BppLogEvent(
                    BppLogFeatureScope.Android,
                    "android.hero_portrait.breakout_failed",
                    storm: ["sprite"]
                ),
                ex,
                () => [("sprite", spriteName)]
            );
            return plan;
        }
        finally
        {
            _breakoutGate.Release();
        }
    }

    private static void Report(string sprite, string reason, int count = 0, long elapsedMs = 0) =>
        BppLog.DebugEvent(
            new BppLogEvent(BppLogFeatureScope.Android, "android.hero_portrait.match_state"),
            () =>
                [
                    ("sprite", sprite),
                    ("reason", reason),
                    ("count", count),
                    ("elapsed_ms", elapsedMs),
                ]
        );
}
