#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include "Host.h"
#include <winsock2.h>
#include <ws2tcpip.h>
#include <bcrypt.h>
#include <algorithm>
#include <chrono>
#include <cstdlib>
#include <cstring>
#include <mutex>
#include <mbedtls/ssl.h>
#include <mbedtls/x509_crt.h>
#include <mbedtls/pk.h>
#include <mbedtls/rsa.h>
#include <mbedtls/sha256.h>
#include <mbedtls/error.h>
#include <mbedtls/threading.h>
#include <psa/crypto.h>

namespace {
    int rng(void*, unsigned char* data, size_t size) {
        return BCryptGenRandom(nullptr, data, (ULONG)size, BCRYPT_USE_SYSTEM_PREFERRED_RNG) == 0 ? 0 : -1;
    }
    void mutexInit(mbedtls_threading_mutex_t* m) { InitializeSRWLock(&m->lock); }
    void mutexFree(mbedtls_threading_mutex_t*) {}
    int mutexLock(mbedtls_threading_mutex_t* m) { AcquireSRWLockExclusive(&m->lock); return 0; }
    int mutexUnlock(mbedtls_threading_mutex_t* m) { ReleaseSRWLockExclusive(&m->lock); return 0; }

    std::string tlsError(int code) {
        char text[160] = {};
        mbedtls_strerror(code, text, sizeof(text));
        return text;
    }

    struct Cert {
        mbedtls_x509_crt v;
        Cert() { mbedtls_x509_crt_init(&v); }
        ~Cert() { mbedtls_x509_crt_free(&v); }
        int parse(const std::string& pem) { return mbedtls_x509_crt_parse(&v, (const unsigned char*)pem.c_str(), pem.size() + 1); }
    };
    struct Key {
        mbedtls_pk_context v;
        Key() { mbedtls_pk_init(&v); }
        ~Key() { mbedtls_pk_free(&v); }
        int parse(const std::string& pem) { return mbedtls_pk_parse_key(&v, (const unsigned char*)pem.c_str(), pem.size() + 1, nullptr, 0, rng, nullptr); }
    };

    typedef std::chrono::steady_clock Clock;

    // Every wait goes through here in short slices, so cancelling and timeouts always work.
    struct Link {
        SOCKET socket = INVALID_SOCKET;
        const std::atomic<bool>* cancelled = nullptr;
        Clock::time_point deadline;
        ~Link() { if (socket != INVALID_SOCKET) closesocket(socket); }

        bool wait(bool forWrite) {
            while (!*cancelled && Clock::now() < deadline) {
                fd_set ready, failed;
                FD_ZERO(&ready); FD_ZERO(&failed);
                FD_SET(socket, &ready); FD_SET(socket, &failed);
                timeval slice = { 0, 100 * 1000 };
                int n = select(0, forWrite ? nullptr : &ready, forWrite ? &ready : nullptr, &failed, &slice);
                if (n < 0 || (n > 0 && FD_ISSET(socket, &failed))) return false;
                if (n > 0) return true;
            }
            return false;
        }
        int send(const unsigned char* data, size_t size) {
            for (;;) {
                int n = ::send(socket, (const char*)data, (int)size, 0);
                if (n >= 0) return n;
                if (WSAGetLastError() != WSAEWOULDBLOCK || !wait(true)) return -1;
            }
        }
        int receive(unsigned char* data, size_t size) {
            for (;;) {
                int n = ::recv(socket, (char*)data, (int)size, 0);
                if (n >= 0) return n;
                if (WSAGetLastError() != WSAEWOULDBLOCK || !wait(false)) return -1;
            }
        }
    };
    int bioSend(void* link, const unsigned char* data, size_t size) {
        int n = ((Link*)link)->send(data, size);
        return n < 0 ? MBEDTLS_ERR_SSL_INTERNAL_ERROR : n;
    }
    int bioReceive(void* link, unsigned char* data, size_t size) {
        int n = ((Link*)link)->receive(data, size);
        return n < 0 ? MBEDTLS_ERR_SSL_TIMEOUT : n;
    }

    struct Tls {
        mbedtls_ssl_context ssl;
        mbedtls_ssl_config config;
        Tls() { mbedtls_ssl_init(&ssl); mbedtls_ssl_config_init(&config); }
        ~Tls() { mbedtls_ssl_free(&ssl); mbedtls_ssl_config_free(&config); }
    };
    // Host certificates are self-signed, so trust means "exactly the certificate seen when pairing".
    int verifyPinned(void* context, mbedtls_x509_crt* peer, int depth, uint32_t* flags) {
        auto pinned = (mbedtls_x509_crt*)context;
        if (depth == 0 && peer->raw.len == pinned->raw.len && memcmp(peer->raw.p, pinned->raw.p, peer->raw.len) == 0) {
            *flags = 0;
            return 0;
        }
        *flags |= MBEDTLS_X509_BADCERT_NOT_TRUSTED;
        return 0;
    }

    struct Winsock {
        bool ok;
        Winsock() { WSADATA data; ok = WSAStartup(MAKEWORD(2, 2), &data) == 0; }
        ~Winsock() { if (ok) WSACleanup(); }
    };
}

extern "C" int mbedtls_hardware_poll(void*, unsigned char* data, size_t size, size_t* written) {
    int result = rng(nullptr, data, size);
    *written = result == 0 ? size : 0;
    return result;
}

namespace ml {
    void cryptoInit() {
        static std::once_flag once;
        std::call_once(once, [] {
            mbedtls_threading_set_alt(mutexInit, mutexFree, mutexLock, mutexUnlock);
            psa_crypto_init();
        });
    }

    bool randomBytes(uint8_t* data, size_t size) { return rng(nullptr, data, size) == 0; }

    void HttpCall::cancel() { cancelled = true; }

    HttpReply HttpCall::run(const HttpRequest& request) {
        cryptoInit();
        HttpReply reply;
        auto fail = [&](const std::string& why) { reply.status = 0; reply.error = cancelled ? "Cancelled" : why; reply.body.clear(); return reply; };
        if (request.host.find_first_of("\r\n ") != std::string::npos || request.path.find_first_of("\r\n ") != std::string::npos)
            return fail("Invalid address");

        Winsock winsock;
        if (!winsock.ok) return fail("Networking is unavailable");

        addrinfo hints = {}, *found = nullptr;
        hints.ai_family = AF_UNSPEC;
        hints.ai_socktype = SOCK_STREAM;
        std::string port = std::to_string(request.port);
        if (getaddrinfo(request.host.c_str(), port.c_str(), &hints, &found) != 0 || !found) return fail("Couldn't find that PC on the network");
        struct Free { addrinfo* a; ~Free() { freeaddrinfo(a); } } freeAddresses{ found };

        // The order matters: the TLS session must be torn down before the socket and certificates it uses.
        Cert clientCert, pinned;
        Key clientKey;
        Link link;
        Tls tls;
        link.cancelled = &cancelled;
        link.deadline = Clock::now() + std::chrono::milliseconds(request.timeoutMs);

        bool connected = false;
        for (addrinfo* a = found; a && !connected && !cancelled; a = a->ai_next) {
            link.socket = ::socket(a->ai_family, a->ai_socktype, a->ai_protocol);
            if (link.socket == INVALID_SOCKET) continue;
            u_long nonBlocking = 1;
            ioctlsocket(link.socket, FIONBIO, &nonBlocking);
            BOOL noDelay = TRUE;
            setsockopt(link.socket, IPPROTO_TCP, TCP_NODELAY, (const char*)&noDelay, sizeof(noDelay));
            if (::connect(link.socket, a->ai_addr, (int)a->ai_addrlen) == 0) connected = true;
            else if (WSAGetLastError() == WSAEWOULDBLOCK && link.wait(true)) {
                int error = 1, size = sizeof(error);
                getsockopt(link.socket, SOL_SOCKET, SO_ERROR, (char*)&error, &size);
                connected = error == 0;
            }
            if (!connected) { closesocket(link.socket); link.socket = INVALID_SOCKET; }
        }
        if (!connected) return fail("The PC didn't answer");

        if (request.tls) {
            int r;
            if (clientCert.parse(request.clientCert) || clientKey.parse(request.clientKey)) return fail("This phone's pairing key is damaged");
            if (pinned.parse(request.pinnedCert)) return fail("This PC isn't paired");
            if ((r = mbedtls_ssl_config_defaults(&tls.config, MBEDTLS_SSL_IS_CLIENT, MBEDTLS_SSL_TRANSPORT_STREAM, MBEDTLS_SSL_PRESET_DEFAULT)) != 0) return fail(tlsError(r));
            mbedtls_ssl_conf_authmode(&tls.config, MBEDTLS_SSL_VERIFY_REQUIRED);
            mbedtls_ssl_conf_ca_chain(&tls.config, &pinned.v, nullptr);
            mbedtls_ssl_conf_verify(&tls.config, verifyPinned, &pinned.v);
            mbedtls_ssl_conf_rng(&tls.config, rng, nullptr);
            if ((r = mbedtls_ssl_conf_own_cert(&tls.config, &clientCert.v, &clientKey.v)) != 0) return fail(tlsError(r));
            if ((r = mbedtls_ssl_setup(&tls.ssl, &tls.config)) != 0) return fail(tlsError(r));
            if ((r = mbedtls_ssl_set_hostname(&tls.ssl, nullptr)) != 0) return fail(tlsError(r));
            mbedtls_ssl_set_bio(&tls.ssl, &link, bioSend, bioReceive, nullptr);
            if ((r = mbedtls_ssl_handshake(&tls.ssl)) != 0)
                return fail(r == MBEDTLS_ERR_X509_CERT_VERIFY_FAILED ? "This PC's identity changed. Pair with it again." : "Secure connection failed: " + tlsError(r));
        }

        std::string head = "GET " + request.path + " HTTP/1.1\r\nHost: " + request.host + ":" + port + "\r\nUser-Agent: Moonlight\r\nConnection: close\r\n\r\n";
        for (size_t sent = 0; sent < head.size();) {
            auto data = (const unsigned char*)head.data() + sent;
            int n = request.tls ? mbedtls_ssl_write(&tls.ssl, data, head.size() - sent) : link.send(data, head.size() - sent);
            if (n <= 0) return fail("The connection dropped");
            sent += n;
        }

        const size_t limit = 24 * 1024 * 1024;
        std::string raw;
        size_t bodyStart = std::string::npos, bodySize = std::string::npos;
        bool chunked = false;
        unsigned char buffer[8192];
        for (;;) {
            int n = request.tls ? mbedtls_ssl_read(&tls.ssl, buffer, sizeof(buffer)) : link.receive(buffer, sizeof(buffer));
            if (n == 0 || n == MBEDTLS_ERR_SSL_PEER_CLOSE_NOTIFY || n == MBEDTLS_ERR_SSL_CONN_EOF) break;
            if (n < 0) return fail("The PC took too long to answer");
            raw.append((const char*)buffer, n);
            if (raw.size() > limit) return fail("The PC sent too much data");
            if (bodyStart == std::string::npos) {
                size_t end = raw.find("\r\n\r\n");
                if (end == std::string::npos) continue;
                bodyStart = end + 4;
                std::string headers = raw.substr(0, end);
                std::transform(headers.begin(), headers.end(), headers.begin(), [](unsigned char c) { return (char)tolower(c); });
                size_t length = headers.find("\r\ncontent-length:");
                if (length != std::string::npos) bodySize = strtoul(headers.c_str() + length + 17, nullptr, 10);
                chunked = headers.find("\r\ntransfer-encoding: chunked") != std::string::npos;
            }
            if (!chunked && bodySize != std::string::npos && raw.size() - bodyStart >= bodySize) break;
            if (chunked && raw.size() >= bodyStart + 5 && raw.compare(raw.size() - 5, 5, "0\r\n\r\n") == 0) break;
        }
        if (bodyStart == std::string::npos || raw.size() < 12 || raw.compare(0, 5, "HTTP/") != 0) return fail("The PC gave an answer Moonlight doesn't understand");
        if (!chunked && bodySize != std::string::npos && raw.size() - bodyStart < bodySize) return fail("The connection dropped");

        reply.status = atoi(raw.c_str() + 9);
        if (!chunked) reply.body.assign(raw.begin() + bodyStart, raw.end());
        else for (size_t at = bodyStart; at < raw.size();) {
            size_t line = raw.find("\r\n", at);
            if (line == std::string::npos) break;
            size_t size = strtoul(raw.c_str() + at, nullptr, 16);
            at = line + 2;
            if (size == 0 || size > raw.size() - at) break;
            reply.body.insert(reply.body.end(), raw.begin() + at, raw.begin() + at + size);
            at += size + 2;
        }
        if (reply.status != 200) reply.error = "The PC answered with HTTP " + std::to_string(reply.status);
        return reply;
    }

    bool createIdentity(std::string& certPem, std::string& keyPem, std::string& error) {
        cryptoInit();
        Key key;
        mbedtls_x509write_cert cert;
        mbedtls_x509write_crt_init(&cert);
        std::vector<unsigned char> pem(8192);
        unsigned char serial[16];
        rng(nullptr, serial, sizeof(serial));
        serial[0] = (serial[0] & 0x7f) | 0x01;
        const char* name = "CN=NVIDIA GameStream Client";
        int r = mbedtls_pk_setup(&key.v, mbedtls_pk_info_from_type(MBEDTLS_PK_RSA));
        if (!r) r = mbedtls_rsa_gen_key(mbedtls_pk_rsa(key.v), rng, nullptr, 2048, 65537);
        if (!r) r = mbedtls_pk_write_key_pem(&key.v, pem.data(), pem.size());
        if (!r) keyPem = (const char*)pem.data();
        if (!r) {
            mbedtls_x509write_crt_set_version(&cert, MBEDTLS_X509_CRT_VERSION_3);
            mbedtls_x509write_crt_set_md_alg(&cert, MBEDTLS_MD_SHA256);
            mbedtls_x509write_crt_set_subject_key(&cert, &key.v);
            mbedtls_x509write_crt_set_issuer_key(&cert, &key.v);
            r = mbedtls_x509write_crt_set_serial_raw(&cert, serial, sizeof(serial));
        }
        if (!r) r = mbedtls_x509write_crt_set_subject_name(&cert, name);
        if (!r) r = mbedtls_x509write_crt_set_issuer_name(&cert, name);
        if (!r) r = mbedtls_x509write_crt_set_validity(&cert, "20200101000000", "20451231235959");
        if (!r) r = mbedtls_x509write_crt_pem(&cert, pem.data(), pem.size(), rng, nullptr);
        if (!r) certPem = (const char*)pem.data();
        mbedtls_x509write_crt_free(&cert);
        if (r) error = tlsError(r);
        return r == 0;
    }

    bool sign(const std::string& keyPem, const Bytes& data, Bytes& signature) {
        cryptoInit();
        Key key;
        unsigned char hash[32];
        size_t size = 0;
        signature.resize(MBEDTLS_PK_SIGNATURE_MAX_SIZE);
        bool ok = key.parse(keyPem) == 0 && mbedtls_sha256(data.data(), data.size(), hash, 0) == 0 &&
            mbedtls_pk_sign(&key.v, MBEDTLS_MD_SHA256, hash, sizeof(hash), signature.data(), signature.size(), &size, rng, nullptr) == 0;
        signature.resize(ok ? size : 0);
        return ok;
    }

    bool verify(const std::string& certPem, const Bytes& data, const Bytes& signature) {
        cryptoInit();
        Cert cert;
        unsigned char hash[32];
        return cert.parse(certPem) == 0 && mbedtls_sha256(data.data(), data.size(), hash, 0) == 0 &&
            mbedtls_pk_verify(&cert.v.pk, MBEDTLS_MD_SHA256, hash, sizeof(hash), signature.data(), signature.size()) == 0;
    }

    bool certSignature(const std::string& certPem, Bytes& signature) {
        cryptoInit();
        Cert cert;
        if (cert.parse(certPem) != 0) return false;
        auto& sig = cert.v.MBEDTLS_PRIVATE(sig);
        signature.assign(sig.p, sig.p + sig.len);
        return true;
    }
}
