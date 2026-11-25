#include <aspl/Driver.hpp>
#include <aspl/IORequestHandler.hpp>

#include <CoreAudio/AudioServerPlugIn.h>

#include <algorithm>
#include <array>
#include <atomic>
#include <cerrno>
#include <chrono>
#include <cstdint>
#include <cstring>
#include <memory>
#include <mutex>
#include <os/log.h>
#include <thread>
#include <vector>
#include <arpa/inet.h>
#include <sys/socket.h>
#include <unistd.h>

namespace {

constexpr UInt32 SampleRate = 48000;
constexpr UInt32 ChannelCount = 1;
constexpr UInt16 AudioPort = 48761;
constexpr size_t PacketSamples = SampleRate / 50;
constexpr size_t RingCapacity = SampleRate;
constexpr size_t PrebufferSamples = PacketSamples * 3;
constexpr size_t MaxBufferedSamples = SampleRate / 4;

os_log_t AudioLogger()
{
    static os_log_t logger = os_log_create(
        "com.gdw.sharecameraaudio.virtual-microphone", "AudioHandler");
    return logger;
}

class AudioHandler final : public aspl::IORequestHandler
{
public:
    AudioHandler()
        : listener_([this] { ReceivePackets(); })
    {
    }

    ~AudioHandler() override
    {
        stopping_.store(true, std::memory_order_release);
        if (socket_ >= 0) {
            shutdown(socket_, SHUT_RDWR);
        }
        if (listener_.joinable()) {
            listener_.join();
        }
        if (socket_ >= 0) {
            close(socket_);
        }
    }

    void OnReadClientInput(const std::shared_ptr<aspl::Client>& client,
        const std::shared_ptr<aspl::Stream>&,
        Float64,
        Float64,
        void* bytes,
        UInt32 bytesCount) override
    {
        auto* output = static_cast<SInt16*>(bytes);
        const size_t requested = bytesCount / sizeof(SInt16);
        const size_t read = Read(output, requested);
        std::fill(output + read, output + requested, 0);
        silenceSamples_.fetch_add(requested - read, std::memory_order_relaxed);
        readCalls_.fetch_add(1, std::memory_order_relaxed);
        if (client) {
            lastClientPID_.store(client->GetProcessID(), std::memory_order_relaxed);
        }
    }

private:
    size_t Read(SInt16* output, size_t count)
    {
        const size_t writeIndex = writeIndex_.load(std::memory_order_acquire);
        size_t readIndex = readIndex_.load(std::memory_order_relaxed);
        size_t available = writeIndex - readIndex;
        const bool isPriming = !primed_.load(std::memory_order_relaxed);
        if (isPriming) {
            if (available < PrebufferSamples) {
                return 0;
            }
            primed_.store(true, std::memory_order_relaxed);
        }
        if ((isPriming || available > MaxBufferedSamples) && available > PrebufferSamples) {
            const size_t staleSamples = available - PrebufferSamples;
            readIndex += staleSamples;
            available = PrebufferSamples;
            readIndex_.store(readIndex, std::memory_order_release);
            staleSamplesSkipped_.fetch_add(staleSamples, std::memory_order_relaxed);
        }
        const size_t countToRead = std::min(count, available);
        size_t nonzeroSamples = 0;
        for (size_t i = 0; i < countToRead; ++i) {
            output[i] = ring_[(readIndex + i) % RingCapacity];
            nonzeroSamples += output[i] != 0;
        }
        readIndex_.store(readIndex + countToRead, std::memory_order_release);
        samplesRead_.fetch_add(countToRead, std::memory_order_relaxed);
        nonzeroSamplesRead_.fetch_add(nonzeroSamples, std::memory_order_relaxed);
        if (countToRead == 0) {
            primed_.store(false, std::memory_order_relaxed);
        }
        return countToRead;
    }

    void ReceivePackets()
    {
        socket_ = socket(AF_INET, SOCK_DGRAM, 0);
        if (socket_ < 0) {
            os_log_with_type(AudioLogger(), OS_LOG_TYPE_ERROR,
                "Unable to create audio UDP socket: errno=%d", errno);
            return;
        }
        sockaddr_in address{};
        address.sin_family = AF_INET;
        address.sin_port = htons(AudioPort);
        address.sin_addr.s_addr = htonl(INADDR_LOOPBACK);

        bool isBound = false;
        for (int attempt = 0; attempt < 20 && !stopping_.load(std::memory_order_acquire); ++attempt) {
            if (bind(socket_, reinterpret_cast<sockaddr*>(&address), sizeof(address)) == 0) {
                isBound = true;
                break;
            }
            const int bindError = errno;
            if (bindError != EADDRINUSE) {
                os_log_with_type(AudioLogger(), OS_LOG_TYPE_ERROR,
                    "Unable to bind audio UDP port %u: errno=%d", AudioPort, bindError);
                return;
            }
            if (attempt == 0) {
                os_log_with_type(AudioLogger(), OS_LOG_TYPE_DEFAULT,
                    "Audio UDP port %u is busy; retrying for transient conflict", AudioPort);
            }
            std::this_thread::sleep_for(std::chrono::milliseconds(250));
        }
        if (!isBound) {
            os_log_with_type(AudioLogger(), OS_LOG_TYPE_ERROR,
                "Unable to bind audio UDP port %u after retries", AudioPort);
            return;
        }
        os_log_with_type(AudioLogger(), OS_LOG_TYPE_INFO,
            "Audio UDP listener bound to 127.0.0.1:%u", AudioPort);

        std::array<SInt16, PacketSamples> packet{};
        while (!stopping_.load(std::memory_order_acquire)) {
            const ssize_t bytes = recv(socket_, packet.data(), sizeof(packet), 0);
            if (bytes <= 0) break;
            const size_t samples = static_cast<size_t>(bytes) / sizeof(SInt16);
            const auto packetCount = receivedPackets_.fetch_add(1, std::memory_order_relaxed) + 1;
            receivedSamples_.fetch_add(samples, std::memory_order_relaxed);
            const size_t writeIndex = writeIndex_.load(std::memory_order_relaxed);
            const size_t readIndex = readIndex_.load(std::memory_order_acquire);
            if (samples > RingCapacity - std::min(RingCapacity, writeIndex - readIndex)) {
                droppedPackets_.fetch_add(1, std::memory_order_relaxed);
                continue;
            }
            for (size_t i = 0; i < samples; ++i) {
                ring_[(writeIndex + i) % RingCapacity] = packet[i];
            }
            writeIndex_.store(writeIndex + samples, std::memory_order_release);
            if (packetCount % 50 == 0) {
                os_log_with_type(AudioLogger(), OS_LOG_TYPE_INFO,
                    "Audio stats: UDP packets=%llu samples=%llu dropped=%llu; "
                    "Core Audio reads=%llu samples=%llu nonzero=%llu silence=%llu "
                    "staleSkipped=%llu clientPID=%d",
                    static_cast<unsigned long long>(packetCount),
                    static_cast<unsigned long long>(
                        receivedSamples_.load(std::memory_order_relaxed)),
                    static_cast<unsigned long long>(
                        droppedPackets_.load(std::memory_order_relaxed)),
                    static_cast<unsigned long long>(
                        readCalls_.load(std::memory_order_relaxed)),
                    static_cast<unsigned long long>(
                        samplesRead_.load(std::memory_order_relaxed)),
                    static_cast<unsigned long long>(
                        nonzeroSamplesRead_.load(std::memory_order_relaxed)),
                    static_cast<unsigned long long>(
                        silenceSamples_.load(std::memory_order_relaxed)),
                    static_cast<unsigned long long>(
                        staleSamplesSkipped_.load(std::memory_order_relaxed)),
                    static_cast<int>(lastClientPID_.load(std::memory_order_relaxed)));
            }
        }
    }

    std::array<SInt16, RingCapacity> ring_{};
    std::atomic<size_t> writeIndex_{0};
    std::atomic<size_t> readIndex_{0};
    std::atomic<bool> stopping_{false};
    std::atomic<uint64_t> receivedPackets_{0};
    std::atomic<uint64_t> receivedSamples_{0};
    std::atomic<uint64_t> droppedPackets_{0};
    std::atomic<uint64_t> readCalls_{0};
    std::atomic<uint64_t> samplesRead_{0};
    std::atomic<uint64_t> nonzeroSamplesRead_{0};
    std::atomic<uint64_t> silenceSamples_{0};
    std::atomic<uint64_t> staleSamplesSkipped_{0};
    std::atomic<pid_t> lastClientPID_{0};
    std::atomic<bool> primed_{false};
    int socket_ = -1;
    std::thread listener_;
};

std::shared_ptr<aspl::Driver> CreateDriver()
{
    auto context = std::make_shared<aspl::Context>();
    aspl::DeviceParameters deviceParameters;
    deviceParameters.Name = "GDW Virtual Microphone";
    deviceParameters.Manufacturer = "GDW";
    deviceParameters.DeviceUID = "com.gdw.sharecameraaudio.virtual-microphone";
    deviceParameters.ModelUID = "com.gdw.sharecameraaudio";
    deviceParameters.SampleRate = SampleRate;
    deviceParameters.ChannelCount = ChannelCount;
    deviceParameters.Latency = PrebufferSamples;

    auto device = std::make_shared<aspl::Device>(context, deviceParameters);
    aspl::StreamParameters streamParameters;
    streamParameters.Direction = aspl::Direction::Input;
    streamParameters.Format = {
        .mSampleRate = SampleRate,
        .mFormatID = kAudioFormatLinearPCM,
        .mFormatFlags = kAudioFormatFlagIsSignedInteger | kAudioFormatFlagsNativeEndian
            | kAudioFormatFlagIsPacked,
        .mBytesPerPacket = sizeof(SInt16),
        .mFramesPerPacket = 1,
        .mBytesPerFrame = sizeof(SInt16),
        .mChannelsPerFrame = ChannelCount,
        .mBitsPerChannel = 16,
    };
    device->AddStreamWithControlsAsync(streamParameters);
    auto handler = std::make_shared<AudioHandler>();
    device->SetIOHandler(handler);

    auto plugin = std::make_shared<aspl::Plugin>(context);
    plugin->AddDevice(device);
    return std::make_shared<aspl::Driver>(context, plugin);
}

} // namespace

extern "C" void* GDWVirtualMicrophoneEntryPoint(CFAllocatorRef, CFUUIDRef typeUUID)
{
    if (!CFEqual(typeUUID, kAudioServerPlugInTypeUUID)) return nullptr;
    static auto driver = CreateDriver();
    return driver->GetReference();
}
