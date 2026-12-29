using System;
using System.Collections.Generic;
using Windows.Data.Json;

namespace Moonlight.Core
{
    public enum PcState { Unknown, Offline, Online }

    public sealed class Pc
    {
        public const int DefaultPort = 47989;

        public string Id = "";              // the host's own unique ID, once it has answered
        public string Name = "";
        public string Address = "";
        public int HttpPort = DefaultPort;
        public int HttpsPort = DefaultPort - 5;
        public string Mac = "";
        public string Certificate = "";     // set by pairing, and the only certificate trusted afterwards

        // Not saved
        public PcState State;
        public int RunningAppId;
        public string AppVersion = "", GfeVersion = "", Gpu = "";
        public int CodecSupport;
        public List<Game> Games;

        public bool IsPaired { get { return Certificate.Length > 0; } }
        public string Key { get { return Id.Length > 0 ? Id : Address + ":" + HttpPort; } }

        public JsonObject ToJson()
        {
            var json = new JsonObject();
            json["id"] = JsonValue.CreateStringValue(Id);
            json["name"] = JsonValue.CreateStringValue(Name);
            json["address"] = JsonValue.CreateStringValue(Address);
            json["http"] = JsonValue.CreateNumberValue(HttpPort);
            json["https"] = JsonValue.CreateNumberValue(HttpsPort);
            json["mac"] = JsonValue.CreateStringValue(Mac);
            json["cert"] = JsonValue.CreateStringValue(Certificate);
            return json;
        }

        public static Pc FromJson(JsonObject json)
        {
            return new Pc
            {
                Id = json.GetNamedString("id", ""),
                Name = json.GetNamedString("name", ""),
                Address = json.GetNamedString("address", ""),
                HttpPort = (int)json.GetNamedNumber("http", DefaultPort),
                HttpsPort = (int)json.GetNamedNumber("https", DefaultPort - 5),
                Mac = json.GetNamedString("mac", ""),
                Certificate = json.GetNamedString("cert", "")
            };
        }
    }

    public sealed class Game
    {
        public int Id;
        public string Name = "";
    }

    // Something went wrong that's worth telling the user, already in plain words.
    public sealed class MoonlightException : Exception
    {
        public MoonlightException(string message) : base(message) { }
    }
}
