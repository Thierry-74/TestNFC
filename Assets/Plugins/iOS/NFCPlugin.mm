// NFCPlugin.mm
// Unity iOS native plugin for NFC tag reading
// Requires iOS 13+ for full tag reading (UID + memory access)
// Supported tag types: ISO 7816, ISO 15693, MiFare, FeliCa, NDEF

#import <CoreNFC/CoreNFC.h>
#import <Foundation/Foundation.h>

// Forward declaration of Unity's message function
extern "C" void UnitySendMessage(const char* obj, const char* method, const char* msg);

// Name of the Unity GameObject receiving callbacks
static const char* kUnityCallbackObject = "NFCManager";

// ------------------------------------------------------------
// Helper: convert NSData bytes to hex string
// ------------------------------------------------------------
static NSString* DataToHexString(NSData* data) {
    if (!data || data.length == 0) return @"";
    const unsigned char* bytes = (const unsigned char*)data.bytes;
    NSMutableString* hex = [NSMutableString stringWithCapacity:data.length * 3];
    for (NSUInteger i = 0; i < data.length; i++) {
        [hex appendFormat:@"%02X", bytes[i]];
        if (i < data.length - 1) [hex appendString:@":"];
    }
    return hex;
}

// ------------------------------------------------------------
// NFCPluginController — handles the CoreNFC session
// ------------------------------------------------------------
API_AVAILABLE(ios(13.0))
@interface NFCPluginController : NSObject <NFCTagReaderSessionDelegate>
@property (nonatomic, strong) NFCTagReaderSession* session;
@property (nonatomic, strong) NSString* alertMessage;
@property (nonatomic) BOOL    writeMode;
@property (nonatomic) NSInteger writeValue;
+ (instancetype)shared;
- (void)startSession:(NSString*)alertMessage;
- (void)startWriteSession:(NSString*)alertMessage value:(NSInteger)value;
- (void)stopSession:(NSString*)reason;
@end

@implementation NFCPluginController

+ (instancetype)shared {
    static NFCPluginController* instance = nil;
    static dispatch_once_t onceToken;
    dispatch_once(&onceToken, ^{ instance = [[NFCPluginController alloc] init]; });
    return instance;
}

- (void)startWriteSession:(NSString*)alertMessage value:(NSInteger)value {
    self.writeMode  = YES;
    self.writeValue = value;
    NSString* msg = alertMessage ?: @"Approchez le tag pour écrire";
    [self startSession:msg];
}

- (void)startSession:(NSString*)alertMessage {
    if (![NFCTagReaderSession readingAvailable]) {
        UnitySendMessage(kUnityCallbackObject, "OnNFCError", "NFC not available on this device");
        return;
    }

    self.alertMessage = alertMessage;
    // NFCPollingISO18092 (FeliCa) requires a separate entitlement
    // (com.apple.developer.nfc.readersession.felica.systemcodes) — omitted to avoid error code 2
    NFCPollingOption pollingOptions =
        NFCPollingISO14443 |  // MiFare, ISO 7816
        NFCPollingISO15693;   // ISO 15693 (ICODE, SLIX...)

    self.session = [[NFCTagReaderSession alloc]
        initWithPollingOption:pollingOptions
        delegate:self
        queue:dispatch_get_main_queue()];
    self.session.alertMessage = alertMessage ?: @"Approchez un tag NFC";
    [self.session beginSession];

    UnitySendMessage(kUnityCallbackObject, "OnNFCSessionStarted", "");
}

- (void)stopSession:(NSString*)reason {
    if (self.session) {
        if (reason && reason.length > 0) {
            [self.session invalidateSessionWithErrorMessage:reason];
        } else {
            [self.session invalidateSession];
        }
        self.session = nil;
    }
}

// ------------------------------------------------------------
// NFCTagReaderSessionDelegate
// ------------------------------------------------------------
- (void)tagReaderSessionDidBecomeActive:(NFCTagReaderSession*)session {
    NSLog(@"[NFC] Session active");
}

- (void)tagReaderSession:(NFCTagReaderSession*)session
        didInvalidateWithError:(NSError*)error {
    self.session = nil;
    if (error.code == NFCReaderSessionInvalidationErrorUserCanceled ||
        error.code == NFCReaderSessionInvalidationErrorSessionTimeout) {
        UnitySendMessage(kUnityCallbackObject, "OnNFCSessionEnded", "");
    } else {
        NSString* msg = [NSString stringWithFormat:@"%@ (code %ld)",
                         error.localizedDescription, (long)error.code];
        UnitySendMessage(kUnityCallbackObject, "OnNFCError", msg.UTF8String);
    }
}

- (void)tagReaderSession:(NFCTagReaderSession*)session
        didDetectTags:(NSArray<__kindof id<NFCTag>>*)tags {
    id<NFCTag> tag = tags.firstObject;
    if (!tag) return;

    [session connectToTag:tag completionHandler:^(NSError* error) {
        if (error) {
            NSString* msg = [NSString stringWithFormat:@"Connect error: %@", error.localizedDescription];
            UnitySendMessage(kUnityCallbackObject, "OnNFCError", msg.UTF8String);
            return;
        }
        if (self.writeMode) {
            [self writeValueToTag:tag session:session];
        } else {
            [self processTag:tag session:session];
        }
    }];
}

// ------------------------------------------------------------
// Tag processing dispatch
// ------------------------------------------------------------
- (void)processTag:(id<NFCTag>)tag session:(NFCTagReaderSession*)session {
    NSMutableDictionary* info = [NSMutableDictionary dictionary];

    if (@available(iOS 13.0, *)) {

        // ---- ISO 7816 (includes NDEF on ISO 14443-4 cards) ----
        if ([tag conformsToProtocol:@protocol(NFCISO7816Tag)]) {
            id<NFCISO7816Tag> iso7816Tag = [tag asNFCISO7816Tag];
            info[@"type"] = @"ISO7816";
            info[@"uid"] = DataToHexString(iso7816Tag.identifier);
            info[@"historicalBytes"] = DataToHexString(iso7816Tag.historicalBytes);
            info[@"applicationData"] = DataToHexString(iso7816Tag.applicationData);
            if (iso7816Tag.initialSelectedAID)
                info[@"aid"] = iso7816Tag.initialSelectedAID;

            [self readISO7816Memory:iso7816Tag info:info session:session];
            return;
        }

        // ---- ISO 15693 ----
        if ([tag conformsToProtocol:@protocol(NFCISO15693Tag)]) {
            id<NFCISO15693Tag> iso15693Tag = [tag asNFCISO15693Tag];
            info[@"type"] = @"ISO15693";
            info[@"uid"] = DataToHexString(iso15693Tag.identifier);
            info[@"icManufacturerCode"] = @(iso15693Tag.icManufacturerCode).stringValue;
            info[@"icSerialNumber"] = DataToHexString(iso15693Tag.icSerialNumber);

            [self readISO15693Memory:iso15693Tag info:info session:session];
            return;
        }

        // ---- MiFare ----
        if ([tag conformsToProtocol:@protocol(NFCMiFareTag)]) {
            id<NFCMiFareTag> mifareTag = [tag asNFCMiFareTag];
            info[@"type"] = [self mifareTypeString:mifareTag.mifareFamily];
            info[@"uid"] = DataToHexString(mifareTag.identifier);
            info[@"historicalBytes"] = DataToHexString(mifareTag.historicalBytes);

            [self readMiFareMemory:mifareTag info:info session:session];
            return;
        }

        // ---- FeliCa ----
        if ([tag conformsToProtocol:@protocol(NFCFeliCaTag)]) {
            id<NFCFeliCaTag> felicaTag = [tag asNFCFeliCaTag];
            info[@"type"] = @"FeliCa";
            info[@"uid"] = DataToHexString(felicaTag.currentIDm);
            info[@"systemCode"] = DataToHexString(felicaTag.currentSystemCode);

            [self sendTagInfo:info session:session];
            return;
        }
    }

    // Unknown tag type
    info[@"type"] = @"Unknown";
    [self sendTagInfo:info session:session];
}

// ------------------------------------------------------------
// ISO 7816 — READ BINARY (read first 16 bytes as example)
// ------------------------------------------------------------
- (void)readISO7816Memory:(id<NFCISO7816Tag>)tag
                    info:(NSMutableDictionary*)info
                 session:(NFCTagReaderSession*)session {
    // Send SELECT FILE (MF) then READ BINARY
    // CLA INS P1  P2  Le
    // 00  B0  00  00  10  → READ BINARY offset 0, length 16
    NSData* readBinaryApdu = [NSData dataWithBytes:"\x00\xB0\x00\x00\x10" length:5];
    NFCISO7816APDU* apdu = [[NFCISO7816APDU alloc] initWithData:readBinaryApdu];

    if (!apdu) {
        [self sendTagInfo:info session:session];
        return;
    }

    [tag sendCommandAPDU:apdu completionHandler:^(NSData* responseData,
                                                   uint8_t sw1, uint8_t sw2,
                                                   NSError* error) {
        if (!error && sw1 == 0x90 && responseData.length > 0) {
            info[@"memory_block_0"] = DataToHexString(responseData);
            info[@"sw"] = [NSString stringWithFormat:@"%02X%02X", sw1, sw2];
        } else {
            info[@"memory_note"] = [NSString stringWithFormat:@"READ BINARY SW=%02X%02X", sw1, sw2];
        }
        [self sendTagInfo:info session:session];
    }];
}

// ------------------------------------------------------------
// ISO 15693 — read system info + first 4 blocks
// ------------------------------------------------------------
- (void)readISO15693Memory:(id<NFCISO15693Tag>)tag
                     info:(NSMutableDictionary*)info
                  session:(NFCTagReaderSession*)session {
    // Get system info first to know block count / block size
    [tag getSystemInfoWithRequestFlag:(NFCISO15693RequestFlagHighDataRate | NFCISO15693RequestFlagAddress)
                   completionHandler:^(NSInteger dsfid, NSInteger afi,
                                       NSInteger blockSize, NSInteger blockCount,
                                       NSInteger icReference, NSError* error) {
        if (!error) {
            info[@"blockSize"]  = @(blockSize + 1).stringValue;
            info[@"blockCount"] = @(blockCount + 1).stringValue;
            info[@"dsfid"] = [NSString stringWithFormat:@"%02lX", (long)dsfid];
            info[@"afi"]   = [NSString stringWithFormat:@"%02lX", (long)afi];
        }

        // Read first 4 blocks (or fewer if less available)
        NSInteger blocksToRead = MIN(4, blockCount + 1);
        NSMutableArray* blockData = [NSMutableArray array];
        __block NSInteger remaining = blocksToRead;

        if (remaining == 0) {
            [self sendTagInfo:info session:session];
            return;
        }

        for (NSInteger i = 0; i < blocksToRead; i++) {
            [tag readSingleBlockWithRequestFlags:(NFCISO15693RequestFlagHighDataRate |
                                                  NFCISO15693RequestFlagAddress)
                                    blockNumber:(uint8_t)i
                              completionHandler:^(NSData* blockRsp, NSError* err) {
                @synchronized(blockData) {
                    if (!err && blockRsp.length > 0) {
                        [blockData addObject:[NSString stringWithFormat:@"[%ld]%@",
                                              (long)i, DataToHexString(blockRsp)]];
                    }
                    remaining--;
                    if (remaining == 0) {
                        info[@"memory_blocks"] = [blockData componentsJoinedByString:@" "];
                        [self sendTagInfo:info session:session];
                    }
                }
            }];
        }
    }];
}

// ------------------------------------------------------------
// MiFare — read header pages (0-3) then user data page 4
// ------------------------------------------------------------
- (void)readMiFareMemory:(id<NFCMiFareTag>)tag
                   info:(NSMutableDictionary*)info
                session:(NFCTagReaderSession*)session {
    if (tag.mifareFamily == NFCMiFareUltralight) {
        // READ from page 4 returns pages 4-7 (16 bytes) — first user data
        uint8_t readUser[2] = {0x30, 0x04};
        NSData* readUserCmd = [NSData dataWithBytes:readUser length:2];
        [tag sendMiFareCommand:readUserCmd
             completionHandler:^(NSData* response, NSError* error) {
            if (!error && response.length >= 1) {
                info[@"memory_pages_4_7"] = DataToHexString(response);
                // Decode stored int from first byte of page 4
                uint8_t storedValue = ((const uint8_t*)response.bytes)[0];
                info[@"stored_value"] = @(storedValue).stringValue;
            }
            [self sendTagInfo:info session:session];
        }];
    } else {
        info[@"memory_note"] = @"MiFare Classic: authentication required to read memory";
        [self sendTagInfo:info session:session];
    }
}

// ------------------------------------------------------------
// MiFare — write int value (0-254) to page 4, byte 0
// ------------------------------------------------------------
- (void)writeValueToTag:(id<NFCTag>)tag session:(NFCTagReaderSession*)session {
    if (@available(iOS 13.0, *)) {
        if (![tag conformsToProtocol:@protocol(NFCMiFareTag)]) {
            [session invalidateSessionWithErrorMessage:@"Tag incompatible (MiFare requis)"];
            UnitySendMessage(kUnityCallbackObject, "OnNFCError", "Tag is not MiFare");
            self.writeMode = NO;
            return;
        }

        id<NFCMiFareTag> mifareTag = [tag asNFCMiFareTag];
        if (mifareTag.mifareFamily != NFCMiFareUltralight) {
            [session invalidateSessionWithErrorMessage:@"Tag incompatible (NTAG requis)"];
            UnitySendMessage(kUnityCallbackObject, "OnNFCError", "Tag is not NTAG/Ultralight");
            self.writeMode = NO;
            return;
        }

        // MiFare Ultralight WRITE: CMD=0xA2  PAGE=0x04  DATA[4]
        uint8_t cmd[6] = {0xA2, 0x04, (uint8_t)self.writeValue, 0x00, 0x00, 0x00};
        NSData* writeCmd = [NSData dataWithBytes:cmd length:6];

        [mifareTag sendMiFareCommand:writeCmd
                   completionHandler:^(NSData* response, NSError* error) {
            self.writeMode = NO;
            if (error) {
                NSString* msg = [NSString stringWithFormat:@"%@ (code %ld)",
                                 error.localizedDescription, (long)error.code];
                [session invalidateSessionWithErrorMessage:@"Erreur d'écriture"];
                UnitySendMessage(kUnityCallbackObject, "OnNFCError", msg.UTF8String);
            } else {
                session.alertMessage = @"Écriture réussie ✓";
                NSString* result = [NSString stringWithFormat:@"%ld", (long)self.writeValue];
                dispatch_after(dispatch_time(DISPATCH_TIME_NOW, (int64_t)(0.5 * NSEC_PER_SEC)),
                               dispatch_get_main_queue(), ^{
                    [session invalidateSession];
                    self.session = nil;
                });
                UnitySendMessage(kUnityCallbackObject, "OnNFCWriteSuccess", result.UTF8String);
            }
        }];
    }
}

// ------------------------------------------------------------
// Build JSON result and send to Unity
// ------------------------------------------------------------
- (void)sendTagInfo:(NSDictionary*)info session:(NFCTagReaderSession*)session {
    NSError* jsonError;
    NSData* jsonData = [NSJSONSerialization dataWithJSONObject:info
                                                       options:0
                                                         error:&jsonError];
    NSString* jsonStr = jsonData
        ? [[NSString alloc] initWithData:jsonData encoding:NSUTF8StringEncoding]
        : [NSString stringWithFormat:@"{\"error\":\"%@\"}", jsonError.localizedDescription];

    UnitySendMessage(kUnityCallbackObject, "OnNFCTagDetected", jsonStr.UTF8String);

    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, (int64_t)(1.0 * NSEC_PER_SEC)),
                   dispatch_get_main_queue(), ^{
        [session invalidateSession];
        self.session = nil;
    });
}

// ------------------------------------------------------------
// Helpers
// ------------------------------------------------------------
- (NSString*)mifareTypeString:(NFCMiFareFamily)family {
    switch (family) {
        case NFCMiFareUnknown:    return @"MiFare_Unknown";
        case NFCMiFareUltralight: return @"MiFare_Ultralight_NTAG";
        case NFCMiFarePlus:       return @"MiFare_Plus";
        case NFCMiFareDESFire:    return @"MiFare_DESFire";
        default:                  return @"MiFare";
    }
}

@end

// ------------------------------------------------------------
// C API — called from Unity C#
// ------------------------------------------------------------
extern "C" {

void NFC_StartSession(const char* alertMessage) {
    if (@available(iOS 13.0, *)) {
        NSString* msg = alertMessage
            ? [NSString stringWithUTF8String:alertMessage]
            : @"Approchez un tag NFC";
        [[NFCPluginController shared] startSession:msg];
    } else {
        UnitySendMessage(kUnityCallbackObject, "OnNFCError", "iOS 13+ required");
    }
}

void NFC_StartWriteSession(int value, const char* alertMessage) {
    if (@available(iOS 13.0, *)) {
        NSString* msg = alertMessage
            ? [NSString stringWithUTF8String:alertMessage]
            : @"Approchez le tag pour écrire";
        [[NFCPluginController shared] startWriteSession:msg value:value];
    } else {
        UnitySendMessage(kUnityCallbackObject, "OnNFCError", "iOS 13+ required");
    }
}

void NFC_StopSession(const char* reason) {
    if (@available(iOS 13.0, *)) {
        NSString* msg = reason ? [NSString stringWithUTF8String:reason] : nil;
        [[NFCPluginController shared] stopSession:msg];
    }
}

bool NFC_IsAvailable() {
    if (@available(iOS 13.0, *)) {
        return [NFCTagReaderSession readingAvailable];
    }
    return false;
}

} // extern "C"
