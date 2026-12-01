namespace AVCoders.Lighting.Tests;

// Examples copied from https://developer.casambi.com/ on 2026-11-19. They are documentation examples, not captures from a network.
public static class CasambiDocumentation
{
    public const string UnitChangedAsDocumented =
        "{\n\t\"controls\": [\n\t\t{\n\t\t\t\"type\": \"Dimmer\",\n\t\t\t\"value\": 0.5\n\t\t}, {\n\t\t\t\"source\": \"" +
        "XY\",\n\t\t\t\"type\": \"Colorsource\"\n\t\t}, {\n\t\t\t\"type\": \"Color\"\n\t\t\t\"x\":0.368343917,\n\t\t\t" +
        "\"y\":0.13,\n\t\t\t\"rgb\":\"rgb(255, 143, 255)\"\n\t\t}, {\n\t\t\t\"min\": 2700,\n\t\t\t\"max\": 6000,\n\t\t" +
        "\t\"type\": \"CCT\",\n\t\t\t\"value\": 6000,\n\t\t\t\"level\": 1\n\t\t}\n\t],\n\t\"method\": \"unitChanged\"," +
        "\n\t\"priority\": 15,\n\t\"id\": 45,\n\t\"groupId\": 0,\n\t\"position\": 2,\n\t\"address\": \"df89c844c301\"," +
        "\n\t\"name\": \"Example Luminaire\",\n\t\"fixtureId\": 1234,\n\t\"type\": \"Luminaire\",\n\t\"condition\": 0," +
        "\n\t\"wire\": 10,\n\t\"sensors\": {},\n\t\"online\": true,\n\t\"activeSceneId\": 0,\n\t\"dimLevel\": 0.5,\n\t" +
        "\"details\": {\n\t\t\"DALI\": {\n\t\t\t\"SERIAL.4456935198821319392\": {\n\t\t\t        \"GTIN\": \"8718696698" +
        "181\",\n\t\t\t        \"ODM\": \"Philips\",\n\t\t\t        \"address\": \"0\",\n\t\t\t        \"device_type\":" +
        " \"6:SR\",\n\t\t\t        \"energy_resettable\": 900,\n\t\t\t        \"energy_total\": 1.5,\n\t\t\t        \"e" +
        "nergy_ts\": 1560345734.924028,\n\t\t\t        \"lamp_time\": 79,\n\t\t\t        \"model\": \"Xitanium 60W 0.08" +
        "-0.35A 300V SR 230V\",\n\t\t\t        \"operating_time\": 16685,\n\t\t\t        \"output_power\": 300,\n\t\t\t" +
        "        \"serial\": \"4456935198821319392\",\n\t\t\t        \"status\": \"02\",\n\t\t\t        \"system_starts" +
        "\": 45\n\t\t\t}\n\t\t},\n\t\t\"OEM\": \"Casambi\",\n\t\t\"fixture_model\": \"ExampleXY\"\n\t},\n\t\"status\": " +
        "\"ok\",\n}";

    public const string PongAsDocumented =
        "{\"response\":\"pong\"}";

    public const string NetworkSessionAsDocumented =
        "{\n    \"VcrTwqLZJ26UYMXxTClmpfZxELcrPUAa\": {\n        \"id\": \"VcrTwqLZJ26UYMXxTClmpfZxELcrPUAa\",\n       " +
        " \"address\": \"a00f251f77aa\",\n        \"name\": \"Dev Network\",\n        \"type\": \"OPEN\",\n        \"gr" +
        "ade\": \"EVOLUTION\",\n        \"sessionId\": \"KDRmwOqerOsTyrr0x9HLrGFe1nknEk3oRoT-Kz3DJ.wx97MTXQXC.ZbWwqt9ze" +
        "0KwC6h3GCTlPsUemX8uvK5Ow__\"\n    }\n}";

    public const string NetworkAsDocumented =
        "{\n    \"id\": \"VcrTwqLZJ26UYMXxTClmpfZxELcrPUAa\",\n    \"name\": \"Demo Room\",\n    \"revision\": 125,\n  " +
        "  \"grade\": \"EVOLUTION\",\n    \"address\": \"b02ef7956bcc\",\n    \"gateway\": {\n        \"name\": \"Demo " +
        "iPad\"\n    },\n    \"type\": \"OPEN\",\n    \"timezone\": \"Europe/Helsinki\",\n    \"photos\": [\n        {" +
        "\n            \"name\": \"Photo\",\n            \"controls\": [],\n            \"image\": \"iR4aIP3vXcB348Piji" +
        "f2d4Y7AnowFbdD\",\n            \"position\": 0\n        },\n        {\n            \"name\": \"Photo\",\n     " +
        "       \"controls\": [],\n            \"image\": \"KLejfitLiEFeiUnhak6ID69VzJhvWYER\",\n            \"position" +
        "\": 1\n        }\n    ],\n    \"units\": {\n        \"12\": {\n            \"id\": 12,\n            \"address" +
        "\": \"80dfc3a5e41d\",\n            \"name\": \"CBM #5656\",\n            \"position\": 0,\n            \"fixtu" +
        "reId\": 5656,\n            \"firmwareVersion\": \"32.10\",\n            \"groupId\": 3,\n            \"labels" +
        "\": {},\n            \"type\": \"Luminaire\"\n        },\n        \"15\": {\n            \"id\": 15,\n        " +
        "    \"address\": \"b3e63c069abc\",\n            \"name\": \"aBc (PIR)\",\n            \"position\": 3,\n      " +
        "      \"fixtureId\": 1202,\n            \"firmwareVersion\": \"32.10\",\n            \"groupId\": 0,\n        " +
        "    \"labels\": {},\n            \"type\": \"Sensor\"\n        },\n        \"18\": {\n            \"id\": 18," +
        "\n            \"address\": \"a01e6079c30f\",\n            \"name\": \"TestZXY\",\n            \"image\": \"7Fw" +
        "3whiOxsfuE6GTR6utJl8OEAPkOd3\",\n            \"position\": 4,\n            \"fixtureId\": 5124,\n            " +
        "\"firmwareVersion\": \"32.10\",\n            \"groupId\": 0,\n            \"labels\": {},\n            \"type" +
        "\": \"Luminaire\"\n        }\n    },\n    \"scenes\": {\n        \"1\": {\n            \"name\": \"Timer\",\n " +
        "           \"id\": 1,\n            \"position\": 0,\n            \"icon\": 0,\n            \"color\": \"#FFFFF" +
        "F\",\n            \"type\": \"REGULAR\",\n            \"hidden\": false,\n            \"units\": {\n          " +
        "      \"12\": {\n                    \"id\": 12\n                }\n            }\n        },\n        \"4\": " +
        "{\n            \"name\": \"Presence\",\n            \"id\": 2,\n            \"position\": 1,\n            \"ic" +
        "on\": 0,\n            \"color\": \"#06FF29\",\n            \"type\": \"REGULAR\",\n            \"hidden\": fal" +
        "se,\n            \"units\": {\n                \"18\": {\n                    \"id\": 18\n                }\n " +
        "           }\n        }\n    },\n    \"groups\": {\n        \"3\": {\n            \"id\": 3,\n            \"na" +
        "me\": \"Demo Group\",\n            \"position\": 2,\n            \"units\": [\n                {\n            " +
        "        \"0\": 12,\n                    \"position\": 0\n                }\n            ]\n        }\n    }\n}";

    public const string UnitStateAsDocumented =
        "{\n    \"id\": 18,\n    \"address\": \"dfe579c30e4f\",\n    \"name\": \"TestUnit\",\n    \"image\": \"456ghkOx" +
        "sfuE6GTR6utJl8OEAPkSqh\",\n    \"position\": 4,\n    \"fixtureId\": 16574,\n    \"firmwareVersion\": \"32.10\"" +
        ",\n    \"groupId\": 0,\n    \"priority\": 3,\n    \"scene\": 0,\n    \"online\": true,\n    \"condition\": 134" +
        ",\n    \"status\": \"status_message\",\n    \"activeSceneId\": 4,\n    \"controls\": [\n        [\n           " +
        " {\n                \"type\": \"Dimmer\",\n                \"value\": 1\n            },\n            {\n      " +
        "          \"source\": \"XY\",\n                \"type\": \"Colorsource\"\n            },\n            {\n     " +
        "           \"x\": 0.14753297508549096,\n                \"y\": 0.13727405959941377,\n                \"rgb\": " +
        "\"rgb(136, 255, 255)\",\n                \"type\": \"Color\"\n            },\n            {\n                " +
        "\"tw\": 23.52941,\n                \"min\": 2700,\n                \"max\": 6000,\n                \"type\": " +
        "\"CCT\",\n                \"value\": 6000,\n                \"level\": 1\n            }\n        ]\n    ],\n  " +
        "  \"dimLevel\": 1,\n    \"type\": \"Luminaire\"\n}";
}
