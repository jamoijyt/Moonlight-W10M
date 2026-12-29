#pragma once
// Moonlight's mbedTLS settings: stock defaults, minus everything a sandboxed phone app can't use.
#include "mbedtls/mbedtls_config.h"
#undef MBEDTLS_FS_IO
#undef MBEDTLS_PSA_CRYPTO_STORAGE_C
#undef MBEDTLS_PSA_ITS_FILE_C
#undef MBEDTLS_TIMING_C
#undef MBEDTLS_NET_C
#undef MBEDTLS_SELF_TEST
#undef MBEDTLS_SSL_PROTO_TLS1_3
#undef MBEDTLS_SSL_EARLY_DATA
#define MBEDTLS_NO_PLATFORM_ENTROPY
#define MBEDTLS_ENTROPY_HARDWARE_ALT
#define MBEDTLS_THREADING_C
#define MBEDTLS_THREADING_ALT
