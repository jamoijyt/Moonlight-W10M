#ifdef MOCK_HOST
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include "MockHost.h"
#include "Host.h"
#include <winsock2.h>
#include <ws2tcpip.h>
#include <enet/enet.h>
#include <opus.h>
#include <mbedtls/aes.h>
#include <mbedtls/gcm.h>
#include <mbedtls/sha256.h>
#include <mbedtls/ssl.h>
#include <mbedtls/x509_crt.h>
#include <mbedtls/pk.h>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdarg>
#include <cstdio>
#include <map>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

using ml::Bytes;
typedef std::chrono::steady_clock Clock;

namespace {
    std::string folder, serverCert, serverKey, clientCert;
    std::wstring logPath;
    std::mutex gate;
    std::string pin;
    std::map<std::string, Bytes> pairing;
    std::atomic<int> runningApp{ 0 }, session{ 0 }, packetSize{ 1024 };
    std::atomic<bool> keyFrame{ false }, streaming{ false }, offerHevc{ false }, sendHevc{ false };
    Bytes inputKey;
    std::atomic<uint32_t> keyId{ 0 };
    const char* games[] = { "Desktop", "Neon Drift", "Hollow Peak", "Star Courier", "Mossgate", "Iron Tide" };

    void note(const char* format, ...) {
        static std::mutex lock;
        std::lock_guard<std::mutex> hold(lock);
        FILE* file = nullptr;
        if (_wfopen_s(&file, logPath.c_str(), L"a") || !file) return;
        va_list args;
        va_start(args, format);
        vfprintf(file, format, args);
        va_end(args);
        fputc('\n', file);
        fclose(file);
    }

    Bytes read(const std::string& name) {
        std::wstring path(folder.begin(), folder.end());
        path += L"\\" + std::wstring(name.begin(), name.end());
        FILE* file = nullptr;
        Bytes data;
        if (_wfopen_s(&file, path.c_str(), L"rb") || !file) { note("missing file %s", name.c_str()); return data; }
        fseek(file, 0, SEEK_END);
        data.resize(ftell(file));
        fseek(file, 0, SEEK_SET);
        fread(data.data(), 1, data.size(), file);
        fclose(file);
        return data;
    }

    std::string hex(const Bytes& data) {
        std::string out;
        char two[3];
        for (auto b : data) { snprintf(two, 3, "%02x", b); out += two; }
        return out;
    }
    Bytes unhex(const std::string& text) {
        Bytes out;
        for (size_t i = 0; i + 1 < text.size(); i += 2) out.push_back((uint8_t)strtoul(text.substr(i, 2).c_str(), nullptr, 16));
        return out;
    }
    Bytes text(const std::string& s) { return Bytes(s.begin(), s.end()); }
    Bytes join(std::initializer_list<Bytes> parts) { Bytes out; for (auto& p : parts) out.insert(out.end(), p.begin(), p.end()); return out; }
    Bytes slice(const Bytes& b, size_t at, size_t n) { return at + n <= b.size() ? Bytes(b.begin() + at, b.begin() + at + n) : Bytes(); }
    Bytes random(size_t n) { Bytes b(n); ml::randomBytes(b.data(), n); return b; }
    Bytes sha(const Bytes& data) { Bytes out(32); mbedtls_sha256(data.data(), data.size(), out.data(), 0); return out; }
    Bytes ecb(const Bytes& data, const Bytes& key, bool encrypt) {
        mbedtls_aes_context aes;
        mbedtls_aes_init(&aes);
        if (encrypt) mbedtls_aes_setkey_enc(&aes, key.data(), 128); else mbedtls_aes_setkey_dec(&aes, key.data(), 128);
        Bytes out(data.size());
        for (size_t i = 0; i + 16 <= data.size(); i += 16) mbedtls_aes_crypt_ecb(&aes, encrypt ? MBEDTLS_AES_ENCRYPT : MBEDTLS_AES_DECRYPT, &data[i], &out[i]);
        mbedtls_aes_free(&aes);
        return out;
    }

    // ---- Web server ----

    std::string argument(const std::string& url, const std::string& name) {
        size_t at = url.find("&" + name + "=");
        if (at == std::string::npos) at = url.find("?" + name + "=");
        if (at == std::string::npos) return "";
        at += name.size() + 2;
        return url.substr(at, url.find_first_of("& ", at) - at);
    }
    std::string xml(const std::string& inside, int status = 200, const std::string& message = "") {
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?><root status_code=\"" + std::to_string(status) + "\"" + (message.empty() ? "" : " status_message=\"" + message + "\"") + ">" + inside + "</root>";
    }

    std::string pair(const std::string& url) {
        std::lock_guard<std::mutex> hold(gate);
        std::string value;
        if (argument(url, "phrase") == "getservercert") {
            clientCert.clear();
            Bytes cert = unhex(argument(url, "clientcert"));
            pairing.clear();
            pairing["cert"] = cert;
            pairing["key"] = slice(sha(join({ unhex(argument(url, "salt")), text(pin) })), 0, 16);
            return xml("<paired>1</paired><plaincert>" + hex(text(serverCert)) + "</plaincert>");
        }
        Bytes key = pairing["key"];
        if (!(value = argument(url, "clientchallenge")).empty()) {
            Bytes signature;
            ml::certSignature(serverCert, signature);
            pairing["secret"] = random(16);
            pairing["challenge"] = random(16);
            Bytes hash = sha(join({ ecb(unhex(value), key, false), signature, pairing["secret"] }));
            return xml("<paired>1</paired><challengeresponse>" + hex(ecb(join({ hash, pairing["challenge"] }), key, true)) + "</challengeresponse>");
        }
        if (!(value = argument(url, "serverchallengeresp")).empty()) {
            pairing["hash"] = ecb(unhex(value), key, false);
            Bytes signature;
            ml::sign(serverKey, pairing["secret"], signature);
            return xml("<paired>1</paired><pairingsecret>" + hex(join({ pairing["secret"], signature })) + "</pairingsecret>");
        }
        if (!(value = argument(url, "clientpairingsecret")).empty()) {
            Bytes data = unhex(value), secret = slice(data, 0, 16), proof(data.begin() + 16, data.end()), signature;
            std::string cert((char*)pairing["cert"].data(), pairing["cert"].size());
            ml::certSignature(cert, signature);
            bool ok = pairing["hash"] == sha(join({ pairing["challenge"], signature, secret })) && ml::verify(cert, secret, proof);
            note("pairing %s", ok ? "accepted" : "rejected");
            if (ok) clientCert = cert;
            return xml(ok ? "<paired>1</paired>" : "<paired>0</paired>");
        }
        return xml(argument(url, "phrase") == "pairchallenge" ? "<paired>1</paired>" : "<paired>0</paired>");
    }

    std::string answer(const std::string& url, bool trusted, std::string& type) {
        std::string path = url.substr(0, url.find('?'));
        type = "application/xml";
        if (path != "/serverinfo") note("%s%s", trusted ? "https " : "http  ", path.c_str());
        if (path == "/serverinfo") {
            int app = runningApp;
            return xml("<hostname>MOCK-PC</hostname><appversion>7.1.431.-1</appversion><GfeVersion>3.23.0.74</GfeVersion><uniqueid>MOCK0001</uniqueid><HttpsPort>57984</HttpsPort><ExternalPort>57989</ExternalPort>"
                "<mac>00:11:22:33:44:55</mac><ServerCodecModeSupport>" + std::string(offerHevc ? "257" : "1") + "</ServerCodecModeSupport><PairStatus>" + std::string(trusted ? "1" : "0") + "</PairStatus><currentgame>" + std::to_string(app) +
                "</currentgame><state>" + (app ? "SUNSHINE_SERVER_BUSY" : "SUNSHINE_SERVER_FREE") + "</state>");
        }
        if (path == "/pair") { if (argument(url, "phrase") == "getservercert") std::this_thread::sleep_for(std::chrono::milliseconds(2500)); return pair(url); }
        if (path == "/unpair") return xml("");
        if (!trusted) return xml("", 401, "The client is not authorized. Certificate verification failed.");
        if (path == "/applist") {
            std::string list;
            for (int i = 0; i < 6; i++) list += "<App><IsHdrSupported>0</IsHdrSupported><AppTitle>" + std::string(games[i]) + "</AppTitle><ID>" + std::to_string(i + 1) + "</ID></App>";
            return xml(list);
        }
        if (path == "/appasset") { type = "image/png"; Bytes art = read("art" + argument(url, "appid") + ".png"); return std::string(art.begin(), art.end()); }
        if (path == "/launch" || path == "/resume") {
            note("mode %s", argument(url, "mode").c_str());
            runningApp = atoi(argument(url, "appid").c_str());
            { std::lock_guard<std::mutex> hold(gate); inputKey = unhex(argument(url, "rikey")); keyId = (uint32_t)strtol(argument(url, "rikeyid").c_str(), nullptr, 10); }
            return xml(std::string(path == "/launch" ? "<gamesession>1</gamesession>" : "<resume>1</resume>") + "<sessionUrl0>rtsp://127.0.0.1:58010</sessionUrl0>");
        }
        if (path == "/cancel") { runningApp = 0; session++; return xml("<cancel>1</cancel>"); }
        return xml("", 404, "Not found");
    }

    int bioSend(void* s, const unsigned char* data, size_t n) { return ::send((SOCKET)(size_t)s, (const char*)data, (int)n, 0); }
    int bioReceive(void* s, unsigned char* data, size_t n) { int r = ::recv((SOCKET)(size_t)s, (char*)data, (int)n, 0); return r < 0 ? MBEDTLS_ERR_SSL_CONN_EOF : r; }
    int rng(void*, unsigned char* data, size_t n) { return ml::randomBytes(data, n) ? 0 : -1; }

    SOCKET listenOn(int port) {
        SOCKET s = ::socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
        sockaddr_in a = {};
        a.sin_family = AF_INET;
        a.sin_port = htons((u_short)port);
        a.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
        if (bind(s, (sockaddr*)&a, sizeof(a)) || listen(s, 8)) note("can't listen on %d (%d)", port, WSAGetLastError());
        return s;
    }

    void web(int port, bool secure) {
        mbedtls_ssl_config config;
        mbedtls_x509_crt cert;
        mbedtls_pk_context key;
        mbedtls_ssl_config_init(&config); mbedtls_x509_crt_init(&cert); mbedtls_pk_init(&key);
        if (secure) {
            mbedtls_x509_crt_parse(&cert, (const unsigned char*)serverCert.c_str(), serverCert.size() + 1);
            mbedtls_pk_parse_key(&key, (const unsigned char*)serverKey.c_str(), serverKey.size() + 1, nullptr, 0, rng, nullptr);
            mbedtls_ssl_config_defaults(&config, MBEDTLS_SSL_IS_SERVER, MBEDTLS_SSL_TRANSPORT_STREAM, MBEDTLS_SSL_PRESET_DEFAULT);
            mbedtls_ssl_conf_rng(&config, rng, nullptr);
            mbedtls_ssl_conf_authmode(&config, MBEDTLS_SSL_VERIFY_OPTIONAL);
            mbedtls_ssl_conf_ca_chain(&config, &cert, nullptr);
            mbedtls_ssl_conf_own_cert(&config, &cert, &key);
        }
        SOCKET server = listenOn(port);
        for (;;) {
            SOCKET client = accept(server, nullptr, nullptr);
            if (client == INVALID_SOCKET) return;
            std::thread([client, secure, &config] {
                mbedtls_ssl_context ssl;
                mbedtls_ssl_init(&ssl);
                bool ok = true, trusted = false;
                if (secure) {
                    mbedtls_ssl_setup(&ssl, &config);
                    mbedtls_ssl_set_bio(&ssl, (void*)(size_t)client, bioSend, bioReceive, nullptr);
                    ok = mbedtls_ssl_handshake(&ssl) == 0;
                    auto peer = ok ? mbedtls_ssl_get_peer_cert(&ssl) : nullptr;
                    std::lock_guard<std::mutex> hold(gate);
                    if (peer && !clientCert.empty()) {
                        mbedtls_x509_crt known;
                        mbedtls_x509_crt_init(&known);
                        trusted = mbedtls_x509_crt_parse(&known, (const unsigned char*)clientCert.c_str(), clientCert.size() + 1) == 0 && known.raw.len == peer->raw.len && !memcmp(known.raw.p, peer->raw.p, peer->raw.len);
                        mbedtls_x509_crt_free(&known);
                    }
                }
                std::string request;
                unsigned char buffer[4096];
                while (ok && request.find("\r\n\r\n") == std::string::npos) {
                    int n = secure ? mbedtls_ssl_read(&ssl, buffer, sizeof(buffer)) : recv(client, (char*)buffer, sizeof(buffer), 0);
                    if (n <= 0) ok = false; else request.append((char*)buffer, n);
                }
                if (ok) {
                    std::string type, url = request.substr(4, request.find(' ', 4) - 4), body = answer(url, trusted, type);
                    std::string reply = "HTTP/1.1 200 OK\r\nContent-Type: " + type + "\r\nContent-Length: " + std::to_string(body.size()) + "\r\nConnection: close\r\n\r\n" + body;
                    for (size_t at = 0; at < reply.size();) {
                        int n = secure ? mbedtls_ssl_write(&ssl, (const unsigned char*)reply.data() + at, reply.size() - at) : ::send(client, reply.data() + at, (int)(reply.size() - at), 0);
                        if (n <= 0) break;
                        at += n;
                    }
                    if (secure) mbedtls_ssl_close_notify(&ssl);
                }
                mbedtls_ssl_free(&ssl);
                shutdown(client, SD_SEND);
                closesocket(client);
            }).detach();
        }
    }

    // ---- Stream ----

    void video(int id);
    void audio(int id);

    void rtsp() {
        SOCKET server = listenOn(58010);
        for (;;) {
            SOCKET client = accept(server, nullptr, nullptr);
            if (client == INVALID_SOCKET) return;
            std::string request;
            char buffer[4096];
            size_t end = std::string::npos, need = 0;
            while (end == std::string::npos || request.size() < end + 4 + need) {
                int n = recv(client, buffer, sizeof(buffer), 0);
                if (n <= 0) break;
                request.append(buffer, n);
                if (end == std::string::npos && (end = request.find("\r\n\r\n")) != std::string::npos) {
                    size_t length = request.find("Content-length:");
                    if (length == std::string::npos) length = request.find("Content-Length:");
                    if (length != std::string::npos && length < end) need = atoi(request.c_str() + length + 15);
                }
            }
            size_t at = request.find("CSeq:");
            int sequence = at == std::string::npos ? 1 : atoi(request.c_str() + at + 5);
            std::string method = request.substr(0, request.find(' ')), extra, body;
            note("rtsp %s", request.substr(0, request.find("\r\n")).c_str());
            if (method == "DESCRIBE") body = "a=x-ss-general.featureFlags:3\r\na=x-ss-general.encryptionSupported:1\r\na=x-ss-general.encryptionRequested:0\r\na=fmtp:97 surround-params=21101\r\n";
            if (method == "DESCRIBE" && offerHevc) body += "sprop-parameter-sets=AAAAAU\r\n";
            size_t codec = request.find("x-nv-vqos[0].bitStreamFormat:");
            if (codec != std::string::npos) { sendHevc = request[codec + 29] == '1'; note("codec %s", sendHevc ? "hevc" : "h264"); }
            if (method == "SETUP") extra = std::string("Session: DEADBEEFCAFE;timeout = 90\r\nTransport: server_port=") + (request.find("audio") < 80 ? "58000" : request.find("video") < 80 ? "57998" : "57999") + "\r\n";
            size_t wanted = request.find("x-nv-video[0].packetSize:");
            if (wanted != std::string::npos) { packetSize = atoi(request.c_str() + wanted + 25); note("packets of %d", packetSize.load()); }
            if (method == "PLAY") { int id = ++session; keyFrame = true; std::thread(video, id).detach(); std::thread(audio, id).detach(); }
            std::string reply = "RTSP/1.0 200 OK\r\nCSeq: " + std::to_string(sequence) + "\r\n" + extra + (body.empty() ? "" : "Content-Length: " + std::to_string(body.size()) + "\r\n") + "\r\n" + body;
            ::send(client, reply.data(), (int)reply.size(), 0);
            shutdown(client, SD_SEND);
            closesocket(client);
        }
    }

    SOCKET waitForPing(int port, sockaddr_in& from, int id) {
        SOCKET s = ::socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
        BOOL yes = TRUE;
        setsockopt(s, SOL_SOCKET, SO_REUSEADDR, (char*)&yes, sizeof(yes));
        int big = 4 * 1024 * 1024;
        setsockopt(s, SOL_SOCKET, SO_SNDBUF, (char*)&big, sizeof(big));
        sockaddr_in a = {};
        a.sin_family = AF_INET;
        a.sin_port = htons((u_short)port);
        a.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
        if (bind(s, (sockaddr*)&a, sizeof(a))) note("can't open udp %d (%d)", port, WSAGetLastError());
        DWORD timeout = 500;
        setsockopt(s, SOL_SOCKET, SO_RCVTIMEO, (char*)&timeout, sizeof(timeout));
        char ping[256];
        int size = sizeof(from);
        while (session == id) if (recvfrom(s, ping, sizeof(ping), 0, (sockaddr*)&from, &size) > 0) { note("ping on %d", port); return s; }
        closesocket(s);
        return INVALID_SOCKET;
    }

    void put32(uint8_t* p, uint32_t v, bool big) { for (int i = 0; i < 4; i++) p[i] = (uint8_t)(v >> (big ? 24 - i * 8 : i * 8)); }

    void video(int id) {
        sockaddr_in to = {};
        SOCKET s = waitForPing(57998, to, id);
        if (s == INVALID_SOCKET) return;
        bool hevc = sendHevc;
        Bytes file = read(hevc ? "mock.h265" : "mock.h264");
        struct Frame { size_t at, size; bool key; };
        std::vector<Frame> frames;
        for (size_t i = 0; i + 5 < file.size(); i++) {
            if (file[i] || file[i + 1] || file[i + 2] || file[i + 3] != 1) continue;
            int kind = hevc ? file[i + 4] >> 1 & 63 : file[i + 4] & 31;
            if (kind == (hevc ? 35 : 9)) { if (!frames.empty()) frames.back().size = i - frames.back().at; frames.push_back({ i, 0, false }); }
            else if (kind == (hevc ? 32 : 7) && !frames.empty()) frames.back().key = true;
        }
        if (frames.empty()) { note("no video frames"); return; }
        frames.back().size = file.size() - frames.back().at;
        note("streaming %d frames", (int)frames.size());
        streaming = true;
        const int payload = packetSize - 16;                // what fits after the packet's own header
        uint16_t sequence = 0;
        uint32_t index = 0, number = 1;
        size_t next = 0;
        // Sunshine takes over a second to start its encoder, long after the app is connected and waiting.
        std::this_thread::sleep_for(std::chrono::milliseconds(1300));
        auto start = Clock::now();
        for (long long tick = 0; session == id; tick++) {
            std::this_thread::sleep_until(start + std::chrono::microseconds(tick * 1000000 / 60));
            if (keyFrame.exchange(false)) { while (!frames[next].key) next = (next + 1) % frames.size(); note("key frame sent as %u", number); }
            auto& frame = frames[next];
            next = (next + 1) % frames.size();
            uint8_t header[8] = { 1, 35, 0, (uint8_t)(frame.key ? 2 : 1), 0, 0, 0, 0 };
            Bytes data(header, header + 8);
            data.insert(data.end(), file.begin() + frame.at, file.begin() + frame.at + frame.size);
            uint32_t count = (uint32_t)((data.size() + payload - 1) / payload);
            data.resize(count * payload);
            for (uint32_t i = 0; i < count; i++) {
                Bytes bytes(32 + payload);
                uint8_t* packet = bytes.data();
                packet[0] = 0x90;
                packet[2] = (uint8_t)(sequence >> 8); packet[3] = (uint8_t)sequence; sequence++;
                put32(packet + 4, (uint32_t)(tick * 1500), true);
                put32(packet + 16, index++ << 8, false);
                put32(packet + 20, number, false);
                packet[24] = (uint8_t)(1 | (i == 0 ? 4 : 0) | (i + 1 == count ? 2 : 0));
                packet[26] = 0x10;
                put32(packet + 28, count << 22 | i << 12, false);
                memcpy(packet + 32, &data[i * payload], payload);
                sendto(s, (char*)packet, (int)bytes.size(), 0, (sockaddr*)&to, sizeof(to));
            }
            number++;
        }
        streaming = false;
        closesocket(s);
        note("video stopped");
    }

    void audio(int id) {
        sockaddr_in to = {};
        SOCKET s = waitForPing(58000, to, id);
        if (s == INVALID_SOCKET) return;
        int error;
        OpusEncoder* encoder = opus_encoder_create(48000, 2, OPUS_APPLICATION_RESTRICTED_LOWDELAY, &error);
        opus_encoder_ctl(encoder, OPUS_SET_VBR(0));
        opus_encoder_ctl(encoder, OPUS_SET_BITRATE(96000));
        Bytes key;
        { std::lock_guard<std::mutex> hold(gate); key = inputKey; }
        auto start = Clock::now();
        uint16_t sequence = 0;
        for (long long tick = 0; session == id; tick++) {
            std::this_thread::sleep_until(start + std::chrono::milliseconds(tick * 5));
            short pcm[480];
            for (int i = 0; i < 240; i++) pcm[i * 2] = pcm[i * 2 + 1] = (short)(300 * sin((tick * 240 + i) * 6.2831853 * 440 / 58000));     // barely audible
            uint8_t packet[1400] = { 0x80, 97 };
            packet[2] = (uint8_t)(sequence >> 8); packet[3] = (uint8_t)sequence; sequence++;
            put32(packet + 4, (uint32_t)(tick * 5), true);
            uint8_t plain[1400];
            int n = opus_encode(encoder, pcm, 240, plain, 1300);
            if (n <= 0) continue;
            int padded = (n / 16 + 1) * 16;
            memset(plain + n, padded - n, padded - n);
            uint8_t iv[16] = {};
            put32(iv, keyId + (uint16_t)(sequence - 1), true);
            mbedtls_aes_context aes;
            mbedtls_aes_init(&aes);
            mbedtls_aes_setkey_enc(&aes, key.data(), 128);
            mbedtls_aes_crypt_cbc(&aes, MBEDTLS_AES_ENCRYPT, padded, iv, plain, packet + 12);
            mbedtls_aes_free(&aes);
            sendto(s, (char*)packet, 12 + padded, 0, (sockaddr*)&to, sizeof(to));
        }
        opus_encoder_destroy(encoder);
        closesocket(s);
    }

    // Writes down what the app sent, so a test can check it.
    void describeInput(const uint8_t* p, size_t n) {
        if (n < 8) return;
        uint32_t magic = p[4] | p[5] << 8 | p[6] << 16 | (uint32_t)p[7] << 24;
        const uint8_t* b = p + 8;
        size_t size = n - 8;
        auto le = [&](size_t i) { return i + 1 < size ? (short)(b[i] | b[i + 1] << 8) : 0; };
        auto be = [&](size_t i) { return i + 1 < size ? (short)(b[i] << 8 | b[i + 1]) : 0; };
        switch (magic) {
            case 0x03: case 0x04: note("key %s %02x mods %d", magic == 3 ? "down" : "up", b[1], b[3]); break;
            case 0x05: note("mouse at %d,%d of %d,%d", be(0), be(2), be(6), be(8)); break;
            case 0x07: note("mouse by %d,%d", be(0), be(2)); break;
            case 0x08: case 0x09: note("button %d %s", b[0], magic == 8 ? "down" : "up"); break;
            case 0x0A: note("scroll %d", be(0)); break;
            case 0x0C: note("pad %d mask %d buttons %04x lt %d rt %d left %d,%d right %d,%d", le(2), le(4), (unsigned short)le(8), b[10], b[11], le(12), le(14), le(16), le(18)); break;
            case 0x17: note("text %.*s", (int)size, (const char*)b); break;
            default: note("input %08x", magic); break;
        }
    }

    void control() {
        ENetAddress address;
        sockaddr_in a = {};
        a.sin_family = AF_INET;
        a.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
        enet_address_set_address(&address, (sockaddr*)&a, sizeof(a));
        enet_address_set_port(&address, 57999);
        ENetHost* host = enet_host_create(AF_INET, &address, 4, 0x30, 0, 0);
        if (!host) { note("can't open the control port"); return; }
        for (;;) {
            ENetEvent event;
            if (enet_host_service(host, &event, 100) <= 0) continue;
            if (event.type == ENET_EVENT_TYPE_CONNECT) note("control connected");
            else if (event.type == ENET_EVENT_TYPE_DISCONNECT) { note("control disconnected"); session++; }
            else if (event.type == ENET_EVENT_TYPE_RECEIVE) {
                const uint8_t* p = event.packet->data;
                size_t n = event.packet->dataLength;
                if (n > 28 && p[0] == 1 && p[1] == 0) {
                    Bytes plain(n - 24), key;
                    { std::lock_guard<std::mutex> hold(gate); key = inputKey; }
                    uint8_t iv[12] = { p[4], p[5], p[6], p[7], 0, 0, 0, 0, 0, 0, 'C', 'C' };
                    mbedtls_gcm_context gcm;
                    mbedtls_gcm_init(&gcm);
                    mbedtls_gcm_setkey(&gcm, MBEDTLS_CIPHER_ID_AES, key.data(), 128);
                    if (mbedtls_gcm_auth_decrypt(&gcm, plain.size(), iv, 12, nullptr, 0, p + 8, 16, p + 24, plain.data())) note("control packet didn't decrypt");
                    else {
                        int type = plain[0] | plain[1] << 8;
                        if (type == 0x0302) { note("key frame requested"); keyFrame = true; }
                        else if (type == 0x0206) describeInput(plain.data() + 4, plain.size() - 4);
                    }
                    mbedtls_gcm_free(&gcm);
                }
                enet_packet_destroy(event.packet);
            }
        }
    }
}

void mockNote(const char* text) {
    std::string line(text);
    while (!line.empty() && line.back() == '\n') line.pop_back();
    note("   core: %s", line.c_str());
}

void MoonlightNative::MockHost::Start(Platform::String^ assetFolder, Platform::String^ logFile) {
    static std::once_flag once;
    std::wstring from(assetFolder->Data());
    logPath = logFile->Data();
    for (wchar_t c : from) folder += (char)c;
    std::call_once(once, [] {
        std::thread([] {
            WSADATA data;
            WSAStartup(MAKEWORD(2, 2), &data);
            enet_initialize();
            std::string error;
            ml::createIdentity(serverCert, serverKey, error);
            std::thread(web, 57984, true).detach();
            std::thread(rtsp).detach();
            std::thread(control).detach();
            note("mock host ready");
            web(57989, false);
        }).detach();
    });
}
void MoonlightNative::MockHost::OfferHevc(bool yes) { offerHevc = yes; }
void MoonlightNative::MockHost::SetPin(Platform::String^ value) {
    std::lock_guard<std::mutex> hold(gate);
    pin.clear();
    for (const wchar_t* c = value->Data(); *c; c++) pin += (char)*c;
}
void MoonlightNative::MockHost::Note(Platform::String^ value) {
    std::string line;
    for (const wchar_t* c = value->Data(); *c; c++) line += (char)*c;
    note("%s", line.c_str());
}
#endif
