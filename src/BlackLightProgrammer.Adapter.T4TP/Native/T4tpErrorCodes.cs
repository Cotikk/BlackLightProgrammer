namespace BlackLightProgrammer.Adapter.T4TP.Native;

public static class T4tpErrorCodes
{
    public static string FormatReturnCodeForInterface(int code, int interfaceTypeValue)
    {
        if (interfaceTypeValue == T4tpInterfaceResolver.InterfaceTypeDali)
        {
            return code switch
            {
                200 => "No OSRAM DALI magic interface found (200). Check the USB cable and Device Manager connection.",
                206 => "DALI magic failed to power the DALI bus (206). Check USB/6V supply and verify DA+/DA- is not shorted.",
                300 => "No LED driver (ECG) found on DALI bus (300). Verify DA+/DA- (dim+/dim-) wiring and ensure 220V AC mains power is ON for the driver.",
                308 => "DALI driver communication failure (308). Verify DA+/DA- (dim+/dim-) wiring and ensure 220V AC mains power is ON for the driver.",
                309 => "DALI bus short circuit detected (309). Check DA+/DA- (dim+/dim-) wiring for shorts.",
                500 => "No LED driver responded on DALI bus (500). Verify DA+/DA- (dim+/dim-) wiring and ensure 220V AC mains power is ON for the driver.",
                _ => FormatReturnCode(code)
            };
        }

        if (interfaceTypeValue is T4tpInterfaceResolver.InterfaceTypeNfc or T4tpInterfaceResolver.InterfaceTypeNfcCom)
        {
            return code switch
            {
                200 => "FEIG NFC reader not found (200). Check the USB cable and Device Manager connection.",
                205 => "FEIG NFC reader communication error (205). Reconnect the USB cable and try again.",
                206 => "FEIG NFC reader failed to initialize or power on (206). Check the USB connection and try again.",
                300 => "No NFC LED driver detected on the FEIG reader pad (300). Align the driver NFC antenna with the reader.",
                301 => "More than one NFC driver detected on the reader pad (301). Place only one driver at a time.",
                308 => "NFC driver communication failure (308). Keep the driver steady on the reader antenna.",
                314 => "Driver mains power (220V AC) is ON during NFC programming (314). Disconnect mains power before writing.",
                318 => "NFC RF password mismatch (318). The driver is protected by a different password.",
                500 => "No NFC LED driver detected on the FEIG reader pad (500). Align the driver NFC antenna with the reader.",
                _ => FormatReturnCode(code)
            };
        }

        return FormatReturnCode(code);
    }

    public static string FormatHardwareException(Exception ex, int interfaceTypeValue)
    {
        ArgumentNullException.ThrowIfNull(ex);

        var typeName = ex.GetType().Name;
        if (interfaceTypeValue == T4tpInterfaceResolver.InterfaceTypeDali)
        {
            if (typeName.Contains("MagicNotFound", StringComparison.OrdinalIgnoreCase))
            {
                return "OSRAM DALI magic was not found. Check the USB cable and Device Manager connection.";
            }

            if (typeName.Contains("MagicDisconnected", StringComparison.OrdinalIgnoreCase))
            {
                return "OSRAM DALI magic was disconnected during the operation. Reconnect the USB cable and try again.";
            }

            if (typeName.Contains("MagicDaliLineFailure", StringComparison.OrdinalIgnoreCase))
            {
                return "DALI bus fault on OSRAM DALI magic. Check DA+/DA- (dim+/dim-) wiring for shorts and verify 220V AC mains power is ON.";
            }

            if (typeName.Contains("MagicDaliTimeout", StringComparison.OrdinalIgnoreCase))
            {
                return "DALI bus timeout on OSRAM DALI magic. Verify DA+/DA- (dim+/dim-) wiring and ensure 220V AC mains power is ON for the driver.";
            }
        }

        if (interfaceTypeValue is T4tpInterfaceResolver.InterfaceTypeNfc or T4tpInterfaceResolver.InterfaceTypeNfcCom)
        {
            if (typeName.Contains("NfcExceptionEcgIsOn", StringComparison.OrdinalIgnoreCase))
            {
                return "Driver mains power (220V AC) is ON during NFC programming (314). Disconnect mains power before writing.";
            }

            if (typeName.Contains("NfcExceptionReadingFailure", StringComparison.OrdinalIgnoreCase) ||
                typeName.Contains("NfcExceptionWritingFailure", StringComparison.OrdinalIgnoreCase) ||
                typeName.Contains("NfcExceptionCrcError", StringComparison.OrdinalIgnoreCase))
            {
                return "NFC driver communication error. Keep the driver steady and aligned with the FEIG reader antenna, then try again.";
            }
        }

        return ex.Message;
    }

    public static string FormatReturnCode(int code) => code switch
    {
        0 => "Success (0)",
        1 => "General application error (1).",
        2 => "Programming API trial period expired (2).",
        101 => "Production file is missing or not readable (101).",
        102 => "Production file format is invalid (102).",
        103 => "Production file uses an unsupported older version (103).",
        104 => "Production file is read-only (104).",
        105 => "Production file upgrade failed (105).",
        200 => "No programming interface found (200). Check USB/COM/DALI/NFC connection.",
        201 => "Programming interface firmware version is unsupported (201).",
        202 => "Wrong programming interface type connected for this operation (202).",
        203 => "Multiple programming interfaces detected; select a specific interface (203).",
        204 => "Programming interface output overloaded or short-circuited (204).",
        205 => "Programming interface communication error (205).",
        206 => "Programming interface failed to power on (206).",
        300 => "No LED driver (ECG) connected or driver is unpowered (300).",
        301 => "More than one LED driver connected when single device is required (301).",
        302 => "Too many LED drivers connected to the programming bus (302).",
        303 => "Wrong LED driver (ECG) model or firmware version connected (303).",
        304 => "LED driver is protected / locked (304).",
        305 => "Invalid unlock password or password mismatch (305).",
        306 => "Unlock password is time-locked (306).",
        307 => "Inconsistent passwords across connected drivers (307).",
        308 => "LED driver communication failure (308).",
        309 => "DALI bus short circuit detected (309).",
        310 => "Luminaire wiring connection error (310).",
        311 => "Post-write verification failed (311).",
        312 => "Programming aborted (312).",
        313 => "Luminaire configuration does not match target driver (313).",
        314 => "Driver mains power is ON during NFC programming; disconnect power before writing (314).",
        315 => "Connected luminaire count exceeds batch size (315).",
        316 => "LED driver is already programmed (316).",
        317 => "Mapping luminaire configuration failed (317).",
        318 => "RF password mismatch during NFC programming (318).",
        319 => "No matching device definition found for GTIN (319).",
        320 => "No matching device definition found for firmware version (320).",
        321 => "No matching device definition found for hardware version (321).",
        322 => "No matching device definition found for firmware/hardware version (322).",
        323 => "Error in vendor device database (323).",
        324 => "Illegal hexadecimal string value in parameter payload (324).",
        325 => "Unlock passwords do not match connected drivers (325).",
        326 => "Different LED driver models detected in batch (326).",
        327 => "Invalid operating mode selected (327).",
        400 => "Operation not supported for multi-driver production file (400).",
        401 => "Parameter is not supported by the target driver (401).",
        402 => "Parameter value was clipped to driver limits (402).",
        500 => "No LED driver connected, DALI unpowered, PROG wiring reversed, or NFC out of range (500).",
        700 => "Hardware programmer not found or COM port held by another application (700).",
        1000 => "Device detection started (1000).",
        1001 => "DALI addressing started (1001).",
        1002 => "Preprocessing started (1002).",
        1003 => "Programming started (1003).",
        1004 => "Post-processing started (1004).",
        1005 => "Verification started (1005).",
        1006 => "Operating mode setting started (1006).",
        1007 => "Programming failed (1007).",
        1008 => "Programming batch size reached (1008).",
        1009 => "Driver read failed (1009).",
        1011 => "Reading canceled by user (1011).",
        1012 => "Waiting for a single LED driver (1012).",
        1013 => "Reading in progress (1013).",
        1014 => "Reading completed (1014).",
        2005 => "LED driver is write-protected by OEM code (2005).",
        _ => $"T4TP hardware return code {code}."
    };
}
