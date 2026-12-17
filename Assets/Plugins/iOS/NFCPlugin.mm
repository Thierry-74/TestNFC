// NFCPlugin.mm
// Unity iOS native plugin for NFC tag reading
// Requires iOS 13+ for full tag reading (UID + memory access)
// Supported tag types: ISO 7816, ISO 15693, MiFare, FeliCa, NDEF

#import <CoreNFC/CoreNFC.h>
#import <Foundation/Foundation.h>
#import <UIKit/UIKit.h>
#import <AudioToolbox/AudioToolbox.h>
#import <AVFoundation/AVFoundation.h>

// Forward declaration of Unity's message function
extern "C" void UnitySendMessage(const char* obj, const char* method, const char* msg);

// Unity player pause control (UnityInterface.h)
extern "C" void UnityPause(int pause);
extern "C" int  UnityIsPaused(void);

// The iOS NFC sheet makes the app "inactive", and Unity pauses its player loop
// in applicationWillResignActive. In continuous mode the sheet stays open, so
// Unity must be resumed, otherwise UnitySendMessage callbacks are never processed.
static void ResumeUnityIfPaused() {
    if (UnityIsPaused()) UnityPause(0);
}

extern "C" void NFC_Feedback(int kind);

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
// Continuous mode: the session stays open after each read (restartPolling)
// so that several cards can be read in a row without re-opening the iOS sheet.
@property (nonatomic) BOOL      continuousMode;
@property (nonatomic, strong) id<NFCTag> currentTag;
+ (instancetype)shared;
- (void)startSession:(NSString*)alertMessage;
- (void)startWriteSession:(NSString*)alertMessage value:(NSInteger)value;
- (void)startContinuousSession:(NSString*)alertMessage;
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
    self.continuousMode = NO;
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

- (void)startContinuousSession:(NSString*)alertMessage {
    self.writeMode      = NO;
    self.continuousMode = YES;
    self.currentTag     = nil;
    [self startSession:alertMessage];
}

- (void)setAlertMessage:(NSString*)alertMessage {
    NSLog(@"[NFC] setAlertMessage %@", alertMessage);
    _alertMessage = alertMessage;
    if (self.session) self.session.alertMessage = alertMessage;
}

- (void)stopSession:(NSString*)reason {
    self.continuousMode = NO;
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
    if (self.continuousMode) {
        // The sheet animation triggers applicationWillResignActive slightly later
        ResumeUnityIfPaused();
        dispatch_after(dispatch_time(DISPATCH_TIME_NOW, (int64_t)(0.5 * NSEC_PER_SEC)),
                       dispatch_get_main_queue(), ^{
            if (self.session == session && self.continuousMode) ResumeUnityIfPaused();
        });
    }
}

- (void)tagReaderSession:(NFCTagReaderSession*)session
        didInvalidateWithError:(NSError*)error {
    NSLog(@"[NFC] didInvalidate code=%ld %@", (long)error.code, error.localizedDescription);
    // A stale session (already replaced by a new one) must not reset the state
    if (self.session != nil && session != self.session) return;
    self.session = nil;
    self.continuousMode = NO;
    if (error.code == NFCReaderSessionInvalidationErrorSessionTimeout) {
        UnitySendMessage(kUnityCallbackObject, "OnNFCSessionEnded", "timeout");
    } else if (error.code == NFCReaderSessionInvalidationErrorUserCanceled) {
        UnitySendMessage(kUnityCallbackObject, "OnNFCSessionEnded", "cancel");
    } else {
        NSString* msg = [NSString stringWithFormat:@"%@ (code %ld)",
                         error.localizedDescription, (long)error.code];
        UnitySendMessage(kUnityCallbackObject, "OnNFCError", msg.UTF8String);
    }
}

- (void)tagReaderSession:(NFCTagReaderSession*)session
        didDetectTags:(NSArray<__kindof id<NFCTag>>*)tags {
    id<NFCTag> tag = tags.firstObject;
    NSLog(@"[NFC] didDetectTags count=%lu uid=%@ continuous=%d paused=%d",
          (unsigned long)tags.count, tag ? [self identifierOfTag:tag] : @"-",
          self.continuousMode, UnityIsPaused());
    if (!tag) return;
    self.currentTag = tag;

    [session connectToTag:tag completionHandler:^(NSError* error) {
        NSLog(@"[NFC] connect done error=%@", error);
        if (error) {
            if (self.continuousMode) {
                // Card removed too fast: keep polling
                [session restartPolling];
                return;
            }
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
// READ from page 4 returns pages 4-7 (16 bytes) — first user data.
// In continuous mode a failed read (card moved away too early) is retried once,
// then dropped silently: polling restarts and the card just has to be presented again.
- (void)readUltralight:(id<NFCMiFareTag>)tag
                  info:(NSMutableDictionary*)info
               session:(NFCTagReaderSession*)session
          attemptsLeft:(int)attemptsLeft {
    uint8_t readUser[2] = {0x30, 0x04};
    NSData* readUserCmd = [NSData dataWithBytes:readUser length:2];
    [tag sendMiFareCommand:readUserCmd
         completionHandler:^(NSData* response, NSError* error) {
        if (!error && response.length >= 1) {
            info[@"memory_pages_4_7"] = DataToHexString(response);
            // Decode stored int from first byte of page 4
            uint8_t storedValue = ((const uint8_t*)response.bytes)[0];
            info[@"stored_value"] = @(storedValue).stringValue;
            [self sendTagInfo:info session:session];
            return;
        }
        if (self.continuousMode) {
            if (attemptsLeft > 1) {
                NSLog(@"[NFC] read failed (%@), retry", error.localizedDescription);
                [self readUltralight:tag info:info session:session attemptsLeft:attemptsLeft - 1];
            } else {
                NSLog(@"[NFC] read failed (%@), dropped -> restartPolling", error.localizedDescription);
                NFC_Feedback(1); // "not recognized" beep: present the card again
                if (self.session == session && self.continuousMode) [session restartPolling];
            }
            return;
        }
        [self sendTagInfo:info session:session];
    }];
}

- (void)readMiFareMemory:(id<NFCMiFareTag>)tag
                   info:(NSMutableDictionary*)info
                session:(NFCTagReaderSession*)session {
    if (tag.mifareFamily == NFCMiFareUltralight) {
        [self readUltralight:tag info:info session:session attemptsLeft:2];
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
                [session invalidateSession];
                self.session = nil;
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

    if (self.continuousMode) {
        // Keep the session open and look for the next card right away
        NSLog(@"[NFC] continuous read sent, paused=%d", UnityIsPaused());
        ResumeUnityIfPaused();
        UnitySendMessage(kUnityCallbackObject, "OnNFCTagDetected", jsonStr.UTF8String);
        [self restartPollingWhenTagLeaves:self.currentTag session:session];
        return;
    }

    // Invalidate immediately — sheet dismisses as fast as iOS allows (~0.3s minimum)
    session.alertMessage = @"✓";
    [session invalidateSession];
    self.session = nil;
    UnitySendMessage(kUnityCallbackObject, "OnNFCTagDetected", jsonStr.UTF8String);
}

// ------------------------------------------------------------
// Helpers
// ------------------------------------------------------------
// Continuous mode: one tap = one read. Before looking for the next card, wait
// until this one has left the field (otherwise a card held against the phone
// would be read again and again). For NTAG/Ultralight, presence is tested
// with a READ command every 100 ms; other tags just wait 0.5 s.
- (void)restartPollingWhenTagLeaves:(id<NFCTag>)tag session:(NFCTagReaderSession*)session {
    if (self.session != session || !self.continuousMode) return;

    void (^restart)(void) = ^{
        if (self.session != session || !self.continuousMode) return;
        NSLog(@"[NFC] card removed -> restartPolling");
        self.currentTag = nil;
        [session restartPolling];
    };

    if (@available(iOS 13.0, *)) {
        if (tag && [tag conformsToProtocol:@protocol(NFCMiFareTag)]) {
            uint8_t read[2] = {0x30, 0x04};
            [[tag asNFCMiFareTag] sendMiFareCommand:[NSData dataWithBytes:read length:2]
                                  completionHandler:^(NSData* response, NSError* error) {
                if (error) { restart(); return; }
                dispatch_after(dispatch_time(DISPATCH_TIME_NOW, (int64_t)(0.1 * NSEC_PER_SEC)),
                               dispatch_get_main_queue(), ^{
                    [self restartPollingWhenTagLeaves:tag session:session];
                });
            }];
            return;
        }
    }
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, (int64_t)(0.5 * NSEC_PER_SEC)),
                   dispatch_get_main_queue(), restart);
}

- (NSString*)identifierOfTag:(id<NFCTag>)tag {
    if (@available(iOS 13.0, *)) {
        if ([tag conformsToProtocol:@protocol(NFCMiFareTag)])
            return DataToHexString([tag asNFCMiFareTag].identifier);
        if ([tag conformsToProtocol:@protocol(NFCISO7816Tag)])
            return DataToHexString([tag asNFCISO7816Tag].identifier);
        if ([tag conformsToProtocol:@protocol(NFCISO15693Tag)])
            return DataToHexString([tag asNFCISO15693Tag].identifier);
    }
    return @"";
}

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

void NFC_StartContinuousSession(const char* alertMessage) {
    if (@available(iOS 13.0, *)) {
        NSString* msg = alertMessage
            ? [NSString stringWithUTF8String:alertMessage]
            : @"Approchez une carte";
        [[NFCPluginController shared] startContinuousSession:msg];
    } else {
        UnitySendMessage(kUnityCallbackObject, "OnNFCError", "iOS 13+ required");
    }
}

void NFC_SetAlertMessage(const char* alertMessage) {
    if (@available(iOS 13.0, *)) {
        if (!alertMessage) return;
        [[NFCPluginController shared] setAlertMessage:[NSString stringWithUTF8String:alertMessage]];
    }
}

// Build an in-memory WAV (16-bit mono PCM) containing a sine beep
static NSData* MakeBeepWav(double frequency, double duration) {
    const int rate = 44100;
    int samples = (int)(rate * duration);
    int fade = rate / 200; // 5 ms fade in/out (no clicks)
    NSMutableData* d = [NSMutableData dataWithLength:44 + samples * 2];
    uint8_t* b = (uint8_t*)d.mutableBytes;
    auto put32 = [&](int o, uint32_t v) { memcpy(b + o, &v, 4); };
    auto put16 = [&](int o, uint16_t v) { memcpy(b + o, &v, 2); };
    memcpy(b, "RIFF", 4); put32(4, 36 + samples * 2); memcpy(b + 8, "WAVEfmt ", 8);
    put32(16, 16); put16(20, 1); put16(22, 1); put32(24, rate); put32(28, rate * 2);
    put16(32, 2); put16(34, 16); memcpy(b + 36, "data", 4); put32(40, samples * 2);
    int16_t* pcm = (int16_t*)(b + 44);
    for (int i = 0; i < samples; i++) {
        double env = MIN(1.0, MIN(i, samples - 1 - i) / (double)fade);
        pcm[i] = (int16_t)(sin(2 * M_PI * frequency * i / rate) * 0.8 * env * 32767);
    }
    return d;
}

static AVAudioPlayer* _beepOk    = nil;
static AVAudioPlayer* _beepError = nil;

// Sound + vibration. The beep is played with the "Playback" audio category:
// it comes out of the loudspeaker even when the iPhone is in silent mode, and
// still plays while the NFC sheet is open (Unity's own audio is suspended then).
// kind: 0 = success, 1 = error
void NFC_Feedback(int kind) {
    NSLog(@"[NFC] Feedback %d", kind);
    if (!_beepOk) {
        _beepOk    = [[AVAudioPlayer alloc] initWithData:MakeBeepWav(1760, 0.08) error:nil];
        _beepError = [[AVAudioPlayer alloc] initWithData:MakeBeepWav(220, 0.25) error:nil];
        [_beepOk prepareToPlay];
        [_beepError prepareToPlay];
    }
    AVAudioSession* audio = [AVAudioSession sharedInstance];
    if (audio.category != AVAudioSessionCategoryPlayback) {
        NSError* err = nil;
        [audio setCategory:AVAudioSessionCategoryPlayback
               withOptions:AVAudioSessionCategoryOptionMixWithOthers error:&err];
        [audio setActive:YES error:&err];
        if (err) NSLog(@"[NFC] audio session error %@", err);
    }
    AVAudioPlayer* p = (kind == 0) ? _beepOk : _beepError;
    p.currentTime = 0;
    [p play];
    AudioServicesPlaySystemSound(kind == 0 ? 1519 : 1521); // haptic: "peek" / "nope"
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
