#import <CoreHaptics/CoreHaptics.h>
#import <Foundation/Foundation.h>
#import <TargetConditionals.h>
#import <UIKit/UIKit.h>
#include <stdint.h>
#include <time.h>

enum {
    BPP_HAPTIC_SOFT_TICK = 0,
    BPP_HAPTIC_BUTTON_TAP = 1,
    BPP_HAPTIC_EVENT_SELECT = 2,
    BPP_HAPTIC_CARD_DROP = 3,
    BPP_HAPTIC_COIN_CLINK = 4,
    BPP_HAPTIC_REROLL = 5,
    BPP_HAPTIC_UPGRADE_SPARK = 6,
    BPP_HAPTIC_SOFT_REJECT = 7,
    BPP_HAPTIC_COMBAT_IMPACT_WIN = 8,
    BPP_HAPTIC_COMBAT_IMPACT_LOSS = 9,
    BPP_HAPTIC_VICTORY_BANNER = 10,
    BPP_HAPTIC_DEFEAT_BANNER = 11,
    BPP_HAPTIC_COUNT = 12,
};

#if !TARGET_OS_SIMULATOR
static const uint64_t kMaxDispatchAgeNs = 150000000ULL;

static BOOL g_core_checked = NO;
static BOOL g_core_supported = NO;
static CHHapticEngine *g_engine = nil;
static BOOL g_engine_started = NO;
static BOOL g_lifecycle_registered = NO;
static CHHapticPattern *g_patterns[BPP_HAPTIC_COUNT];

static UIImpactFeedbackGenerator *g_rigid_gen = nil;
static UIImpactFeedbackGenerator *g_soft_gen = nil;
static UIImpactFeedbackGenerator *g_medium_gen = nil;
static UIImpactFeedbackGenerator *g_heavy_gen = nil;
static UINotificationFeedbackGenerator *g_notification_gen = nil;

static BOOL bpp_ios_app_active(void) {
    UIApplication *app = UIApplication.sharedApplication;
    return app != nil && app.applicationState == UIApplicationStateActive;
}

static CHHapticEvent *bpp_transient(NSTimeInterval t, float intensity, float sharpness) {
    CHHapticEventParameter *i = [[CHHapticEventParameter alloc]
        initWithParameterID:CHHapticEventParameterIDHapticIntensity
                      value:intensity];
    CHHapticEventParameter *s = [[CHHapticEventParameter alloc]
        initWithParameterID:CHHapticEventParameterIDHapticSharpness
                      value:sharpness];
    return [[CHHapticEvent alloc] initWithEventType:CHHapticEventTypeHapticTransient
                                         parameters:@[i, s]
                                       relativeTime:t];
}

static CHHapticEvent *bpp_continuous(
    NSTimeInterval t,
    NSTimeInterval duration,
    float intensity,
    float sharpness
) {
    CHHapticEventParameter *i = [[CHHapticEventParameter alloc]
        initWithParameterID:CHHapticEventParameterIDHapticIntensity
                      value:intensity];
    CHHapticEventParameter *s = [[CHHapticEventParameter alloc]
        initWithParameterID:CHHapticEventParameterIDHapticSharpness
                      value:sharpness];
    return [[CHHapticEvent alloc] initWithEventType:CHHapticEventTypeHapticContinuous
                                         parameters:@[i, s]
                                       relativeTime:t
                                           duration:duration];
}

static CHHapticParameterCurve *bpp_curve(
    CHHapticDynamicParameterID param_id,
    NSTimeInterval start_time,
    float start_val,
    NSTimeInterval duration,
    float end_val
) {
    CHHapticParameterCurveControlPoint *p0 =
        [[CHHapticParameterCurveControlPoint alloc] initWithRelativeTime:0.0 value:start_val];
    CHHapticParameterCurveControlPoint *p1 =
        [[CHHapticParameterCurveControlPoint alloc] initWithRelativeTime:duration value:end_val];
    return [[CHHapticParameterCurve alloc] initWithParameterID:param_id
                                                 controlPoints:@[p0, p1]
                                                  relativeTime:start_time];
}

static CHHapticParameterCurve *bpp_curve_reset(
    CHHapticDynamicParameterID param_id,
    NSTimeInterval start_time,
    float start_val,
    NSTimeInterval duration,
    float end_val,
    NSTimeInterval reset_offset,
    float reset_val
) {
    CHHapticParameterCurveControlPoint *p0 =
        [[CHHapticParameterCurveControlPoint alloc] initWithRelativeTime:0.0 value:start_val];
    CHHapticParameterCurveControlPoint *p1 =
        [[CHHapticParameterCurveControlPoint alloc] initWithRelativeTime:duration value:end_val];
    CHHapticParameterCurveControlPoint *p2 =
        [[CHHapticParameterCurveControlPoint alloc] initWithRelativeTime:reset_offset value:reset_val];
    return [[CHHapticParameterCurve alloc] initWithParameterID:param_id
                                                 controlPoints:@[p0, p1, p2]
                                                  relativeTime:start_time];
}

static CHHapticPattern *bpp_ios_pattern_for(int cue) {
    if (cue < 0 || cue >= BPP_HAPTIC_COUNT) return nil;
    if (g_patterns[cue]) return g_patterns[cue];

    NSArray<CHHapticEvent *> *events = nil;
    NSArray<CHHapticParameterCurve *> *curves = @[];
    switch (cue) {
        case BPP_HAPTIC_SOFT_TICK:
            events = @[bpp_transient(0.0, 0.34f, 0.88f)];
            break;
        case BPP_HAPTIC_BUTTON_TAP:
            events = @[bpp_transient(0.0, 0.46f, 0.92f)];
            break;
        case BPP_HAPTIC_EVENT_SELECT:
            events = @[
                bpp_transient(0.0, 0.52f, 0.74f),
                bpp_transient(0.036, 0.30f, 0.42f),
            ];
            break;
        case BPP_HAPTIC_CARD_DROP:
            events = @[
                bpp_transient(0.0, 0.64f, 0.22f),
                bpp_transient(0.028, 0.22f, 0.14f),
            ];
            break;
        case BPP_HAPTIC_COIN_CLINK:
            events = @[
                bpp_transient(0.0, 0.56f, 0.80f),
                bpp_transient(0.052, 0.38f, 0.96f),
            ];
            break;
        case BPP_HAPTIC_REROLL:
            events = @[
                bpp_transient(0.0, 0.32f, 0.82f),
                bpp_transient(0.044, 0.42f, 0.88f),
                bpp_transient(0.090, 0.56f, 0.95f),
            ];
            break;
        case BPP_HAPTIC_UPGRADE_SPARK:
            events = @[
                bpp_continuous(0.0, 0.100, 1.0f, 0.50f),
                bpp_transient(0.108, 0.78f, 0.92f),
            ];
            curves = @[
                bpp_curve_reset(
                    CHHapticDynamicParameterIDHapticIntensityControl,
                    0.0, 0.18f, 0.100, 0.58f, 0.102, 1.0f
                ),
                bpp_curve_reset(
                    CHHapticDynamicParameterIDHapticSharpnessControl,
                    0.0, -0.25f, 0.100, 0.28f, 0.102, 0.0f
                ),
            ];
            break;
        case BPP_HAPTIC_SOFT_REJECT:
            events = @[
                bpp_transient(0.0, 0.42f, 0.18f),
                bpp_transient(0.075, 0.30f, 0.10f),
            ];
            break;
        case BPP_HAPTIC_COMBAT_IMPACT_WIN:
            events = @[
                bpp_transient(0.0, 0.98f, 0.18f),
                bpp_continuous(0.014, 0.140, 1.0f, 0.12f),
            ];
            curves = @[
                bpp_curve(CHHapticDynamicParameterIDHapticIntensityControl, 0.014, 0.55f, 0.140, 0.0f),
            ];
            break;
        case BPP_HAPTIC_COMBAT_IMPACT_LOSS:
            events = @[
                bpp_transient(0.0, 0.76f, 0.14f),
                bpp_continuous(0.014, 0.105, 1.0f, 0.10f),
            ];
            curves = @[
                bpp_curve(CHHapticDynamicParameterIDHapticIntensityControl, 0.014, 0.38f, 0.105, 0.0f),
            ];
            break;
        case BPP_HAPTIC_VICTORY_BANNER:
            events = @[
                bpp_transient(0.0, 0.44f, 0.46f),
                bpp_transient(0.082, 0.64f, 0.68f),
                bpp_transient(0.172, 0.92f, 0.88f),
                bpp_continuous(0.186, 0.110, 1.0f, 0.78f),
            ];
            curves = @[
                bpp_curve(CHHapticDynamicParameterIDHapticIntensityControl, 0.186, 0.34f, 0.110, 0.0f),
            ];
            break;
        case BPP_HAPTIC_DEFEAT_BANNER:
            events = @[
                bpp_transient(0.0, 0.68f, 0.20f),
                bpp_transient(0.110, 0.48f, 0.08f),
                bpp_continuous(0.122, 0.150, 1.0f, 0.08f),
            ];
            curves = @[
                bpp_curve(CHHapticDynamicParameterIDHapticIntensityControl, 0.122, 0.30f, 0.150, 0.0f),
            ];
            break;
        default:
            return nil;
    }

    NSError *err = nil;
    CHHapticPattern *pattern = [[CHHapticPattern alloc] initWithEvents:events
                                                       parameterCurves:curves
                                                                 error:&err];
    if (!pattern) return nil;
    g_patterns[cue] = pattern;
    return pattern;
}

static void bpp_ios_register_lifecycle_once(void) {
    if (g_lifecycle_registered) return;
    g_lifecycle_registered = YES;
    NSNotificationCenter *nc = [NSNotificationCenter defaultCenter];
    [nc addObserverForName:UIApplicationWillResignActiveNotification
                    object:nil
                     queue:[NSOperationQueue mainQueue]
                usingBlock:^(__unused NSNotification *note) {
                    g_engine_started = NO;
                }];
    [nc addObserverForName:UIApplicationDidEnterBackgroundNotification
                    object:nil
                     queue:[NSOperationQueue mainQueue]
                usingBlock:^(__unused NSNotification *note) {
                    g_engine_started = NO;
                }];
}

static CHHapticEngine *bpp_ios_ensure_engine(void) {
    if (!g_core_checked) {
        g_core_checked = YES;
        g_core_supported = [CHHapticEngine capabilitiesForHardware].supportsHaptics;
    }
    if (!g_core_supported) return nil;

    bpp_ios_register_lifecycle_once();
    if (!g_engine) {
        NSError *err = nil;
        CHHapticEngine *engine = [[CHHapticEngine alloc] initAndReturnError:&err];
        if (!engine) return nil;
        engine.playsHapticsOnly = YES;
        engine.autoShutdownEnabled = YES;
        engine.stoppedHandler = ^(CHHapticEngineStoppedReason reason) {
            (void)reason;
            dispatch_async(dispatch_get_main_queue(), ^{
                g_engine_started = NO;
            });
        };
        engine.resetHandler = ^{
            dispatch_async(dispatch_get_main_queue(), ^{
                g_engine_started = NO;
            });
        };
        g_engine = engine;
    }
    return g_engine;
}

static BOOL bpp_ios_try_core_haptics(int cue, BOOL prepare_only) {
    @try {
        CHHapticEngine *engine = bpp_ios_ensure_engine();
        if (!engine) return NO;

        NSError *err = nil;
        if (!g_engine_started) {
            if (![engine startAndReturnError:&err]) return NO;
            g_engine_started = YES;
        }
        CHHapticPattern *pattern = bpp_ios_pattern_for(cue);
        if (!pattern) return NO;
        if (prepare_only) return YES;

        id<CHHapticPatternPlayer> player = [engine createPlayerWithPattern:pattern error:&err];
        if (!player) return NO;
        if ([player startAtTime:CHHapticTimeImmediate error:&err]) return YES;

        g_engine_started = NO;
        if (![engine startAndReturnError:&err]) return NO;
        g_engine_started = YES;
        player = [engine createPlayerWithPattern:pattern error:&err];
        return player != nil && [player startAtTime:CHHapticTimeImmediate error:&err];
    } @catch (NSException *exception) {
        (void)exception;
        g_engine_started = NO;
        return NO;
    }
}

static void bpp_ios_perform_uikit_fallback(int cue, BOOL prepare_only) {
    switch (cue) {
        case BPP_HAPTIC_SOFT_TICK:
        case BPP_HAPTIC_BUTTON_TAP:
        case BPP_HAPTIC_COIN_CLINK:
        case BPP_HAPTIC_REROLL: {
            if (!g_rigid_gen)
                g_rigid_gen = [[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleRigid];
            if (prepare_only) { [g_rigid_gen prepare]; return; }
            CGFloat intensity = (cue == BPP_HAPTIC_SOFT_TICK) ? 0.50 :
                                (cue == BPP_HAPTIC_BUTTON_TAP) ? 0.68 : 0.82;
            [g_rigid_gen impactOccurredWithIntensity:intensity];
            return;
        }
        case BPP_HAPTIC_CARD_DROP:
        case BPP_HAPTIC_SOFT_REJECT: {
            if (!g_soft_gen)
                g_soft_gen = [[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleSoft];
            if (prepare_only) { [g_soft_gen prepare]; return; }
            [g_soft_gen impactOccurredWithIntensity:(cue == BPP_HAPTIC_CARD_DROP ? 0.85 : 0.65)];
            return;
        }
        case BPP_HAPTIC_EVENT_SELECT:
        case BPP_HAPTIC_UPGRADE_SPARK:
        case BPP_HAPTIC_COMBAT_IMPACT_LOSS: {
            if (!g_medium_gen)
                g_medium_gen = [[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleMedium];
            if (prepare_only) { [g_medium_gen prepare]; return; }
            CGFloat intensity = (cue == BPP_HAPTIC_EVENT_SELECT) ? 0.72 : 0.92;
            [g_medium_gen impactOccurredWithIntensity:intensity];
            return;
        }
        case BPP_HAPTIC_COMBAT_IMPACT_WIN: {
            if (!g_heavy_gen)
                g_heavy_gen = [[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleHeavy];
            if (prepare_only) { [g_heavy_gen prepare]; return; }
            [g_heavy_gen impactOccurredWithIntensity:1.0];
            return;
        }
        case BPP_HAPTIC_VICTORY_BANNER:
        case BPP_HAPTIC_DEFEAT_BANNER: {
            if (!g_notification_gen)
                g_notification_gen = [[UINotificationFeedbackGenerator alloc] init];
            if (prepare_only) { [g_notification_gen prepare]; return; }
            UINotificationFeedbackType type = (cue == BPP_HAPTIC_VICTORY_BANNER)
                ? UINotificationFeedbackTypeSuccess
                : UINotificationFeedbackTypeError;
            [g_notification_gen notificationOccurred:type];
            return;
        }
        default:
            return;
    }
}

static void bpp_ios_perform_on_main(int cue, BOOL prepare_only) {
    if (cue < 0 || cue >= BPP_HAPTIC_COUNT) return;
    if (!bpp_ios_app_active()) return;
    if (bpp_ios_try_core_haptics(cue, prepare_only)) return;
    bpp_ios_perform_uikit_fallback(cue, prepare_only);
}
#endif

__attribute__((visibility("default"), used))
void bpp_ios_haptic_prepare(int cue) {
#if !TARGET_OS_SIMULATOR
    if ([NSThread isMainThread]) {
        bpp_ios_perform_on_main(cue, YES);
        return;
    }
    uint64_t enqueued_ns = clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
    dispatch_async(dispatch_get_main_queue(), ^{
        if (clock_gettime_nsec_np(CLOCK_UPTIME_RAW) - enqueued_ns > kMaxDispatchAgeNs) return;
        bpp_ios_perform_on_main(cue, YES);
    });
#else
    (void)cue;
#endif
}

__attribute__((visibility("default"), used))
void bpp_ios_haptic(int cue) {
#if !TARGET_OS_SIMULATOR
    if ([NSThread isMainThread]) {
        bpp_ios_perform_on_main(cue, NO);
        return;
    }
    uint64_t enqueued_ns = clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
    dispatch_async(dispatch_get_main_queue(), ^{
        if (clock_gettime_nsec_np(CLOCK_UPTIME_RAW) - enqueued_ns > kMaxDispatchAgeNs) return;
        bpp_ios_perform_on_main(cue, NO);
    });
#else
    (void)cue;
#endif
}
