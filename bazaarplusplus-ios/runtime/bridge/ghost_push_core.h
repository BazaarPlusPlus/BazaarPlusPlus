#ifndef BPP_GHOST_PUSH_CORE_H
#define BPP_GHOST_PUSH_CORE_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>
#include <string.h>

#ifdef __cplusplus
extern "C" {
#endif

enum {
    BPP_GHOST_PUSH_LOCATOR_LEN = 22,
    BPP_GHOST_PUSH_MIN_TOKEN_BYTES = 32,
    BPP_GHOST_PUSH_MAX_TOKEN_BYTES = 128,
    BPP_GHOST_PUSH_MAX_CREDENTIALS_BYTES = 4096,
    BPP_GHOST_PUSH_PERMISSION_UNKNOWN = 0,
    BPP_GHOST_PUSH_PERMISSION_DENIED = 1,
    BPP_GHOST_PUSH_PERMISSION_AUTHORIZED = 2,
};

static inline bool bpp_ghost_push_is_valid_locator(const char *str, size_t len) {
    if (str == NULL || len != BPP_GHOST_PUSH_LOCATOR_LEN) {
        return false;
    }
    for (size_t i = 0; i < len; i++) {
        unsigned char ch = (unsigned char)str[i];
        bool ok = (ch >= 'A' && ch <= 'Z') ||
                  (ch >= 'a' && ch <= 'z') ||
                  (ch >= '0' && ch <= '9') ||
                  ch == '-' || ch == '_';
        if (!ok) {
            return false;
        }
    }
    return true;
}

static inline size_t bpp_ghost_push_format_token_hex(
    const uint8_t *bytes,
    size_t len,
    char *out,
    size_t out_cap
) {
    static const char kHexDigits[] = "0123456789abcdef";
    if (bytes == NULL || out == NULL) {
        return 0;
    }
    if (len < BPP_GHOST_PUSH_MIN_TOKEN_BYTES || len > BPP_GHOST_PUSH_MAX_TOKEN_BYTES) {
        return 0;
    }
    size_t hex_len = len * 2u;
    if (out_cap < hex_len + 1u) {
        return 0;
    }
    for (size_t i = 0; i < len; i++) {
        uint8_t byte = bytes[i];
        out[i * 2u] = kHexDigits[(byte >> 4) & 0x0Fu];
        out[i * 2u + 1u] = kHexDigits[byte & 0x0Fu];
    }
    out[hex_len] = '\0';
    return hex_len;
}

static inline int bpp_ghost_push_copy_utf8(
    const char *src,
    size_t src_len,
    uint8_t *dst,
    int capacity
) {
    if (src == NULL || dst == NULL || capacity <= 0) {
        return 0;
    }
    if (src_len == 0 || src_len > (size_t)capacity) {
        return 0;
    }
    memcpy(dst, src, src_len);
    return (int)src_len;
}

#ifdef __cplusplus
}
#endif

#endif
