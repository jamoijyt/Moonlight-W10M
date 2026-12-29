#pragma once
// Plain C++ (no WinRT) so the desktop test program can use exactly the same code as the phone.
#include <atomic>
#include <cstdint>
#include <string>
#include <vector>

namespace ml {
    typedef std::vector<uint8_t> Bytes;

    struct HttpReply {
        int status = 0;         // HTTP status, or 0 if the request never got an answer
        std::string error;      // empty on success
        Bytes body;
    };

    struct HttpRequest {
        std::string host, path;
        int port = 0, timeoutMs = 5000;
        bool tls = false;
        std::string pinnedCert, clientCert, clientKey;   // PEM, only needed for TLS
    };

    // One GET. cancel() may be called from another thread, for example to give up on a PIN prompt.
    class HttpCall {
    public:
        HttpReply run(const HttpRequest& request);
        void cancel();
    private:
        std::atomic<bool> cancelled{ false };
    };

    void cryptoInit();
    bool randomBytes(uint8_t* data, size_t size);
    bool createIdentity(std::string& certPem, std::string& keyPem, std::string& error);
    bool sign(const std::string& keyPem, const Bytes& data, Bytes& signature);
    bool verify(const std::string& certPem, const Bytes& data, const Bytes& signature);
    bool certSignature(const std::string& certPem, Bytes& signature);
}
