#import <CoreHaptics/CoreHaptics.h>
#import <Foundation/Foundation.h>
#import <TargetConditionals.h>
#import <UIKit/UIKit.h>
#include <math.h>
#include <stdatomic.h>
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
    BPP_HAPTIC_STORAGE_OPEN = 12,
    BPP_HAPTIC_STORAGE_CLOSE = 13,
    BPP_HAPTIC_CARD_LAND = 14,
    BPP_HAPTIC_BOARD_SLAM = 15,
    BPP_HAPTIC_SKILL_SLAM = 16,
    BPP_HAPTIC_COMBAT_HEAVY_HIT = 17,
    BPP_HAPTIC_COUNT = 18,
};

#if !TARGET_OS_SIMULATOR
static const uint64_t kMaxDispatchAgeNs = 150000000ULL;
static const uint64_t kPrewarmIdleNs = 1000000000ULL;
enum {
    BPP_HAPTIC_MOD_CACHE_SIZE = 32,
};

typedef struct {
    int cue;
    int scale_q;
    int bias_q;
    __strong id<CHHapticPatternPlayer> player;
} BppModPlayerSlot;

static BOOL g_core_checked = NO;
static BOOL g_core_supported = NO;
static CHHapticEngine *g_engine = nil;
static BOOL g_engine_started = NO;
static BOOL g_engine_starting = NO;
static uint64_t g_start_generation = 0;
static _Atomic uint64_t g_engine_epoch = 0;
static uint64_t g_last_activity_ns = 0;
static BOOL g_lifecycle_registered = NO;
static CHHapticPattern *g_patterns[BPP_HAPTIC_COUNT];
static id<CHHapticPatternPlayer> g_players[BPP_HAPTIC_COUNT];
static BppModPlayerSlot g_mod_cache[BPP_HAPTIC_MOD_CACHE_SIZE];
static int g_mod_cache_next = 0;
static id<CHHapticPatternPlayer> g_active_player = nil;

static UISelectionFeedbackGenerator *g_selection_gen = nil;
static UIImpactFeedbackGenerator *g_rigid_gen = nil;
static UIImpactFeedbackGenerator *g_soft_gen = nil;
static UIImpactFeedbackGenerator *g_medium_gen = nil;
static UIImpactFeedbackGenerator *g_heavy_gen = nil;
static UINotificationFeedbackGenerator *g_notification_gen = nil;

static BOOL bpp_ios_app_active(void) {
    UIApplication *app = UIApplication.sharedApplication;
    return app != nil && app.applicationState == UIApplicationStateActive;
}

static void bpp_ios_clear_players(void) {
    g_active_player = nil;
    for (int i = 0; i < BPP_HAPTIC_COUNT; i++) {
        g_players[i] = nil;
    }
    for (int i = 0; i < BPP_HAPTIC_MOD_CACHE_SIZE; i++) {
        g_mod_cache[i].cue = -1;
        g_mod_cache[i].scale_q = 0;
        g_mod_cache[i].bias_q = 0;
        g_mod_cache[i].player = nil;
    }
    g_mod_cache_next = 0;
}

static BOOL bpp_ios_cue_is_fixed(int cue) {
    switch (cue) {
        case BPP_HAPTIC_UPGRADE_SPARK:
        case BPP_HAPTIC_COMBAT_IMPACT_WIN:
        case BPP_HAPTIC_COMBAT_IMPACT_LOSS:
        case BPP_HAPTIC_VICTORY_BANNER:
        case BPP_HAPTIC_DEFEAT_BANNER:
            return YES;
        default:
            return NO;
    }
}

static float bpp_ios_clamp_scale(float value) {
    if (isnan(value)) return 1.0f;
    if (value < 0.15f) return 0.15f;
    if (value > 1.0f) return 1.0f;
    return value;
}

static float bpp_ios_clamp_bias(float value) {
    if (isnan(value)) return 0.0f;
    if (value < -0.50f) return -0.50f;
    if (value > 0.50f) return 0.50f;
    return value;
}

static float bpp_ios_clamp_unit(float value, float min_val) {
    if (value < min_val) return min_val;
    if (value > 1.0f) return 1.0f;
    return value;
}

static void bpp_ios_invalidate_engine_state(BOOL clear_players) {
    g_start_generation++;
    atomic_fetch_add(&g_engine_epoch, 1ULL);
    g_engine_started = NO;
    g_engine_starting = NO;
    if (clear_players) {
        bpp_ios_clear_players();
    } else {
        g_active_player = nil;
    }
}

static void bpp_ios_stop_active_player(void) {
    id<CHHapticPatternPlayer> active = g_active_player;
    g_active_player = nil;
    if (!active) return;

    NSError *stop_err = nil;
    if (![active stopAtTime:CHHapticTimeImmediate error:&stop_err]) {
        for (int i = 0; i < BPP_HAPTIC_COUNT; i++) {
            if (g_players[i] == active) {
                g_players[i] = nil;
            }
        }
        for (int i = 0; i < BPP_HAPTIC_MOD_CACHE_SIZE; i++) {
            if (g_mod_cache[i].player == active) {
                g_mod_cache[i].cue = -1;
                g_mod_cache[i].player = nil;
            }
        }
    }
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

static CHHapticEvent *bpp_transient_mod(
    NSTimeInterval t,
    float intensity,
    float sharpness,
    float scale,
    float bias
) {
    return bpp_transient(
        t,
        bpp_ios_clamp_unit(intensity * scale, 0.05f),
        bpp_ios_clamp_unit(sharpness + bias, 0.0f)
    );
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

static CHHapticPattern *bpp_ios_build_pattern(int cue, float scale, float bias) {
    if (cue < 0 || cue >= BPP_HAPTIC_COUNT) return nil;

    NSArray<CHHapticEvent *> *events = nil;
    NSArray<CHHapticParameterCurve *> *curves = @[];
    switch (cue) {
        case BPP_HAPTIC_SOFT_TICK:
            events = @[bpp_transient_mod(0.0, 0.58f, 0.68f, scale, bias)];
            break;
        case BPP_HAPTIC_BUTTON_TAP:
            events = @[bpp_transient_mod(0.0, 0.72f, 0.64f, scale, bias)];
            break;
        case BPP_HAPTIC_EVENT_SELECT:
            events = @[
                bpp_transient_mod(0.0, 0.84f, 0.44f, scale, bias),
                bpp_transient_mod(0.038, 0.44f, 0.68f, scale, bias),
            ];
            break;
        case BPP_HAPTIC_CARD_DROP:
            events = @[bpp_transient_mod(0.0, 0.94f, 0.18f, scale, bias)];
            break;
        case BPP_HAPTIC_COIN_CLINK:
            events = @[
                bpp_transient_mod(0.0, 0.76f, 0.78f, scale, bias),
                bpp_transient_mod(0.060, 0.58f, 0.92f, scale, bias),
            ];
            break;
        case BPP_HAPTIC_REROLL:
            events = @[
                bpp_transient_mod(0.0, 0.56f, 0.54f, scale, bias),
                bpp_transient_mod(0.050, 0.72f, 0.68f, scale, bias),
                bpp_transient_mod(0.104, 0.90f, 0.82f, scale, bias),
            ];
            break;
        case BPP_HAPTIC_UPGRADE_SPARK:
            events = @[
                bpp_continuous(0.0, 0.090, 1.0f, 0.50f),
                bpp_transient(0.102, 0.96f, 0.80f),
            ];
            curves = @[
                bpp_curve_reset(
                    CHHapticDynamicParameterIDHapticIntensityControl,
                    0.0, 0.26f, 0.090, 0.72f, 0.093, 1.0f
                ),
                bpp_curve_reset(
                    CHHapticDynamicParameterIDHapticSharpnessControl,
                    0.0, -0.22f, 0.090, 0.24f, 0.093, 0.0f
                ),
            ];
            break;
        case BPP_HAPTIC_SOFT_REJECT:
            events = @[
                bpp_transient_mod(0.0, 0.68f, 0.24f, scale, bias),
                bpp_transient_mod(0.080, 0.56f, 0.16f, scale, bias),
            ];
            break;
        case BPP_HAPTIC_COMBAT_IMPACT_WIN:
            events = @[
                bpp_transient(0.0, 1.00f, 0.26f),
                bpp_continuous(0.014, 0.080, 1.0f, 0.14f),
            ];
            curves = @[
                bpp_curve(CHHapticDynamicParameterIDHapticIntensityControl, 0.014, 0.58f, 0.080, 0.0f),
            ];
            break;
        case BPP_HAPTIC_COMBAT_IMPACT_LOSS:
            events = @[
                bpp_transient(0.0, 0.88f, 0.16f),
                bpp_continuous(0.014, 0.074, 1.0f, 0.10f),
            ];
            curves = @[
                bpp_curve(CHHapticDynamicParameterIDHapticIntensityControl, 0.014, 0.42f, 0.074, 0.0f),
            ];
            break;
        case BPP_HAPTIC_VICTORY_BANNER:
            events = @[
                bpp_transient(0.0, 0.62f, 0.48f),
                bpp_transient(0.085, 0.82f, 0.68f),
                bpp_transient(0.175, 1.00f, 0.84f),
                bpp_continuous(0.189, 0.086, 1.0f, 0.72f),
            ];
            curves = @[
                bpp_curve(CHHapticDynamicParameterIDHapticIntensityControl, 0.189, 0.38f, 0.086, 0.0f),
            ];
            break;
        case BPP_HAPTIC_DEFEAT_BANNER:
            events = @[
                bpp_transient(0.183, 0.92f, 0.16f),
                bpp_continuous(0.197, 0.092, 1.0f, 0.08f),
                bpp_transient(0.333, 0.48f, 0.14f),
            ];
            curves = @[
                bpp_curve_reset(
                    CHHapticDynamicParameterIDHapticIntensityControl,
                    0.197, 0.36f, 0.092, 0.0f, 0.096, 1.0f
                ),
            ];
            break;
        case BPP_HAPTIC_STORAGE_OPEN:
            events = @[
                bpp_transient_mod(0.0, 0.60f, 0.72f, scale, bias),
                bpp_transient_mod(0.246, 0.78f, 0.24f, scale, bias),
            ];
            break;
        case BPP_HAPTIC_STORAGE_CLOSE:
            events = @[
                bpp_transient_mod(0.0, 0.54f, 0.54f, scale, bias),
                bpp_transient_mod(0.167, 0.84f, 0.18f, scale, bias),
                bpp_transient_mod(0.206, 0.46f, 0.78f, scale, bias),
            ];
            break;
        case BPP_HAPTIC_CARD_LAND:
            events = @[bpp_transient_mod(0.0, 0.74f, 0.20f, scale, bias)];
            break;
        case BPP_HAPTIC_BOARD_SLAM:
            events = @[
                bpp_transient_mod(0.0, 0.98f, 0.24f, scale, bias),
                bpp_continuous(0.010, 0.052, 1.0f, bpp_ios_clamp_unit(0.14f + bias * 0.5f, 0.0f)),
                bpp_transient_mod(0.083, 0.42f, 0.36f, scale, bias),
            ];
            curves = @[
                bpp_curve_reset(
                    CHHapticDynamicParameterIDHapticIntensityControl,
                    0.010,
                    bpp_ios_clamp_unit(0.42f * scale, 0.05f),
                    0.052,
                    0.0f,
                    0.056,
                    1.0f
                ),
            ];
            break;
        case BPP_HAPTIC_SKILL_SLAM:
            events = @[
                bpp_transient_mod(0.0, 0.92f, 0.56f, scale, bias),
                bpp_continuous(0.010, 0.032, 1.0f, bpp_ios_clamp_unit(0.48f + bias * 0.5f, 0.0f)),
                bpp_transient_mod(0.184, 0.42f, 0.74f, scale, bias),
            ];
            curves = @[
                bpp_curve_reset(
                    CHHapticDynamicParameterIDHapticIntensityControl,
                    0.010,
                    bpp_ios_clamp_unit(0.26f * scale, 0.05f),
                    0.032,
                    0.0f,
                    0.036,
                    1.0f
                ),
            ];
            break;
        case BPP_HAPTIC_COMBAT_HEAVY_HIT:
            events = @[
                bpp_transient_mod(0.0, 0.96f, 0.34f, scale, bias),
                bpp_continuous(0.010, 0.046, 1.0f, bpp_ios_clamp_unit(0.16f + bias * 0.5f, 0.0f)),
            ];
            curves = @[
                bpp_curve_reset(
                    CHHapticDynamicParameterIDHapticIntensityControl,
                    0.010,
                    bpp_ios_clamp_unit(0.48f * scale, 0.05f),
                    0.046,
                    0.0f,
                    0.050,
                    1.0f
                ),
            ];
            break;
        default:
            return nil;
    }

    NSError *err = nil;
    return [[CHHapticPattern alloc] initWithEvents:events
                                   parameterCurves:curves
                                             error:&err];
}

static CHHapticPattern *bpp_ios_pattern_for(int cue) {
    if (cue < 0 || cue >= BPP_HAPTIC_COUNT) return nil;
    if (g_patterns[cue]) return g_patterns[cue];

    CHHapticPattern *pattern = bpp_ios_build_pattern(cue, 1.0f, 0.0f);
    if (!pattern) return nil;
    g_patterns[cue] = pattern;
    return pattern;
}

static id<CHHapticPatternPlayer> bpp_ios_player_for(CHHapticEngine *engine, int cue) {
    if (!engine || cue < 0 || cue >= BPP_HAPTIC_COUNT) return nil;
    if (g_players[cue]) return g_players[cue];

    CHHapticPattern *pattern = bpp_ios_pattern_for(cue);
    if (!pattern) return nil;

    NSError *err = nil;
    id<CHHapticPatternPlayer> player = [engine createPlayerWithPattern:pattern error:&err];
    if (!player) return nil;
    g_players[cue] = player;
    return player;
}

static id<CHHapticPatternPlayer> bpp_ios_player_for_modulated(
    CHHapticEngine *engine,
    int cue,
    float scale,
    float bias
) {
    if (!engine || cue < 0 || cue >= BPP_HAPTIC_COUNT) return nil;
    if (bpp_ios_cue_is_fixed(cue)) {
        return bpp_ios_player_for(engine, cue);
    }

    int scale_q = (int)lroundf(scale * 100.0f);
    int bias_q = (int)lroundf(bias * 100.0f);
    if (scale_q == 100 && bias_q == 0) {
        return bpp_ios_player_for(engine, cue);
    }

    for (int i = 0; i < BPP_HAPTIC_MOD_CACHE_SIZE; i++) {
        if (
            g_mod_cache[i].player != nil
            && g_mod_cache[i].cue == cue
            && g_mod_cache[i].scale_q == scale_q
            && g_mod_cache[i].bias_q == bias_q
        ) {
            return g_mod_cache[i].player;
        }
    }

    CHHapticPattern *pattern = bpp_ios_build_pattern(
        cue,
        (float)scale_q / 100.0f,
        (float)bias_q / 100.0f
    );
    if (!pattern) return nil;

    NSError *err = nil;
    id<CHHapticPatternPlayer> player = [engine createPlayerWithPattern:pattern error:&err];
    if (!player) return nil;

    int slot = g_mod_cache_next;
    g_mod_cache_next = (g_mod_cache_next + 1) % BPP_HAPTIC_MOD_CACHE_SIZE;
    g_mod_cache[slot].cue = cue;
    g_mod_cache[slot].scale_q = scale_q;
    g_mod_cache[slot].bias_q = bias_q;
    g_mod_cache[slot].player = player;
    return player;
}

static void bpp_ios_register_lifecycle_once(void) {
    if (g_lifecycle_registered) return;
    g_lifecycle_registered = YES;
    NSNotificationCenter *nc = [NSNotificationCenter defaultCenter];
    [nc addObserverForName:UIApplicationWillResignActiveNotification
                    object:nil
                     queue:[NSOperationQueue mainQueue]
                usingBlock:^(__unused NSNotification *note) {
                    bpp_ios_stop_active_player();
                    bpp_ios_invalidate_engine_state(NO);
                }];
    [nc addObserverForName:UIApplicationDidEnterBackgroundNotification
                    object:nil
                     queue:[NSOperationQueue mainQueue]
                usingBlock:^(__unused NSNotification *note) {
                    bpp_ios_stop_active_player();
                    bpp_ios_invalidate_engine_state(NO);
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
        __weak CHHapticEngine *weak_engine = engine;
        engine.stoppedHandler = ^(CHHapticEngineStoppedReason reason) {
            (void)reason;
            uint64_t seen_epoch = atomic_load(&g_engine_epoch);
            dispatch_async(dispatch_get_main_queue(), ^{
                CHHapticEngine *strong_engine = weak_engine;
                if (!strong_engine || g_engine != strong_engine) return;
                if (atomic_load(&g_engine_epoch) != seen_epoch) return;
                bpp_ios_invalidate_engine_state(NO);
            });
        };
        engine.resetHandler = ^{
            uint64_t seen_epoch = atomic_load(&g_engine_epoch);
            dispatch_async(dispatch_get_main_queue(), ^{
                CHHapticEngine *strong_engine = weak_engine;
                if (!strong_engine || g_engine != strong_engine) return;
                if (atomic_load(&g_engine_epoch) != seen_epoch) return;
                bpp_ios_invalidate_engine_state(YES);
            });
        };
        g_engine = engine;
    }
    return g_engine;
}

static BOOL bpp_ios_try_core_haptics(
    int cue,
    BOOL prepare_only,
    float intensity_scale,
    float sharpness_bias
) {
    @try {
        CHHapticEngine *engine = bpp_ios_ensure_engine();
        if (!engine) return NO;

        if (prepare_only) {
            (void)bpp_ios_player_for(engine, cue);
            uint64_t now_ns = clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
            BOOL needs_wake = !g_engine_started
                || g_last_activity_ns == 0
                || (now_ns - g_last_activity_ns > kPrewarmIdleNs);
            if (needs_wake && !g_engine_starting) {
                g_engine_starting = YES;
                uint64_t gen = ++g_start_generation;
                [engine startWithCompletionHandler:^(NSError *start_err) {
                    dispatch_async(dispatch_get_main_queue(), ^{
                        if (gen != g_start_generation) return;
                        g_engine_starting = NO;
                        if (!start_err && bpp_ios_app_active()) {
                            g_engine_started = YES;
                            atomic_fetch_add(&g_engine_epoch, 1ULL);
                            g_last_activity_ns = clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
                        } else {
                            g_engine_started = NO;
                        }
                    });
                }];
            }
            return YES;
        }

        float scale = bpp_ios_clamp_scale(intensity_scale);
        float bias = bpp_ios_clamp_bias(sharpness_bias);
        NSError *err = nil;
        if (!g_engine_started) {
            g_start_generation++;
            g_engine_starting = NO;
            if (![engine startAndReturnError:&err]) return NO;
            g_engine_started = YES;
            atomic_fetch_add(&g_engine_epoch, 1ULL);
        }

        id<CHHapticPatternPlayer> player = bpp_ios_player_for_modulated(engine, cue, scale, bias);
        if (!player) return NO;

        if (g_active_player != nil && g_active_player != player) {
            bpp_ios_stop_active_player();
        }
        if ([player startAtTime:CHHapticTimeImmediate error:&err]) {
            g_active_player = player;
            g_last_activity_ns = clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
            return YES;
        }

        bpp_ios_invalidate_engine_state(YES);
        if (![engine startAndReturnError:&err]) return NO;
        g_engine_started = YES;
        atomic_fetch_add(&g_engine_epoch, 1ULL);
        player = bpp_ios_player_for_modulated(engine, cue, scale, bias);
        if (player != nil && [player startAtTime:CHHapticTimeImmediate error:&err]) {
            g_active_player = player;
            g_last_activity_ns = clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
            return YES;
        }
        bpp_ios_invalidate_engine_state(YES);
        return NO;
    } @catch (NSException *exception) {
        (void)exception;
        bpp_ios_invalidate_engine_state(YES);
        return NO;
    }
}

static void bpp_ios_perform_uikit_fallback(int cue, BOOL prepare_only, float intensity_scale) {
    CGFloat scale = (CGFloat)bpp_ios_clamp_scale(intensity_scale);
    switch (cue) {
        case BPP_HAPTIC_SOFT_TICK:
        case BPP_HAPTIC_BUTTON_TAP:
        case BPP_HAPTIC_COIN_CLINK:
        case BPP_HAPTIC_REROLL:
        case BPP_HAPTIC_SKILL_SLAM: {
            if (!g_rigid_gen)
                g_rigid_gen = [[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleRigid];
            if (prepare_only) { [g_rigid_gen prepare]; return; }
            CGFloat intensity = (cue == BPP_HAPTIC_SOFT_TICK) ? 0.60 :
                                (cue == BPP_HAPTIC_BUTTON_TAP) ? 0.74 :
                                (cue == BPP_HAPTIC_SKILL_SLAM) ? 0.92 : 0.86;
            [g_rigid_gen impactOccurredWithIntensity:intensity * scale];
            return;
        }
        case BPP_HAPTIC_CARD_LAND:
        case BPP_HAPTIC_STORAGE_OPEN:
        case BPP_HAPTIC_STORAGE_CLOSE:
        case BPP_HAPTIC_CARD_DROP:
        case BPP_HAPTIC_SOFT_REJECT: {
            if (!g_soft_gen)
                g_soft_gen = [[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleSoft];
            if (prepare_only) { [g_soft_gen prepare]; return; }
            CGFloat intensity = (cue == BPP_HAPTIC_CARD_LAND) ? 0.74 :
                                (cue == BPP_HAPTIC_STORAGE_OPEN) ? 0.78 :
                                (cue == BPP_HAPTIC_STORAGE_CLOSE) ? 0.84 :
                                (cue == BPP_HAPTIC_CARD_DROP) ? 0.92 : 0.72;
            [g_soft_gen impactOccurredWithIntensity:intensity * scale];
            return;
        }
        case BPP_HAPTIC_EVENT_SELECT:
        case BPP_HAPTIC_UPGRADE_SPARK:
        case BPP_HAPTIC_COMBAT_IMPACT_LOSS: {
            if (!g_medium_gen)
                g_medium_gen = [[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleMedium];
            if (prepare_only) { [g_medium_gen prepare]; return; }
            CGFloat intensity = (cue == BPP_HAPTIC_EVENT_SELECT) ? 0.84 : 0.92;
            [g_medium_gen impactOccurredWithIntensity:intensity * scale];
            return;
        }
        case BPP_HAPTIC_COMBAT_IMPACT_WIN:
        case BPP_HAPTIC_BOARD_SLAM:
        case BPP_HAPTIC_COMBAT_HEAVY_HIT: {
            if (!g_heavy_gen)
                g_heavy_gen = [[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleHeavy];
            if (prepare_only) { [g_heavy_gen prepare]; return; }
            CGFloat intensity = (cue == BPP_HAPTIC_COMBAT_IMPACT_WIN) ? 1.0 : 0.94;
            [g_heavy_gen impactOccurredWithIntensity:intensity * scale];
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
        default: {
            if (!g_selection_gen)
                g_selection_gen = [[UISelectionFeedbackGenerator alloc] init];
            if (prepare_only) { [g_selection_gen prepare]; return; }
            [g_selection_gen selectionChanged];
            return;
        }
    }
}

static void bpp_ios_perform_on_main(
    int cue,
    BOOL prepare_only,
    float intensity_scale,
    float sharpness_bias
) {
    if (cue < 0 || cue >= BPP_HAPTIC_COUNT) return;
    if (!bpp_ios_app_active()) return;
    if (bpp_ios_cue_is_fixed(cue)) {
        intensity_scale = 1.0f;
        sharpness_bias = 0.0f;
    }
    if (bpp_ios_try_core_haptics(cue, prepare_only, intensity_scale, sharpness_bias)) return;
    bpp_ios_perform_uikit_fallback(cue, prepare_only, intensity_scale);
}
#endif

__attribute__((visibility("default"), used))
void bpp_ios_haptic_prepare(int cue) {
#if !TARGET_OS_SIMULATOR
    if ([NSThread isMainThread]) {
        bpp_ios_perform_on_main(cue, YES, 1.0f, 0.0f);
        return;
    }
    uint64_t enqueued_ns = clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
    dispatch_async(dispatch_get_main_queue(), ^{
        if (clock_gettime_nsec_np(CLOCK_UPTIME_RAW) - enqueued_ns > kMaxDispatchAgeNs) return;
        bpp_ios_perform_on_main(cue, YES, 1.0f, 0.0f);
    });
#else
    (void)cue;
#endif
}

__attribute__((visibility("default"), used))
void bpp_ios_haptic_scaled(int cue, float intensity_scale, float sharpness_bias) {
#if !TARGET_OS_SIMULATOR
    if ([NSThread isMainThread]) {
        bpp_ios_perform_on_main(cue, NO, intensity_scale, sharpness_bias);
        return;
    }
    uint64_t enqueued_ns = clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
    dispatch_async(dispatch_get_main_queue(), ^{
        if (clock_gettime_nsec_np(CLOCK_UPTIME_RAW) - enqueued_ns > kMaxDispatchAgeNs) return;
        bpp_ios_perform_on_main(cue, NO, intensity_scale, sharpness_bias);
    });
#else
    (void)cue;
    (void)intensity_scale;
    (void)sharpness_bias;
#endif
}

__attribute__((visibility("default"), used))
void bpp_ios_haptic(int cue) {
    bpp_ios_haptic_scaled(cue, 1.0f, 0.0f);
}
