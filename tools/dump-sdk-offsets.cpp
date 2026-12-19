// Emit the byte offsets of LMU's shared-memory layout as JSON.
//
// WHY THIS EXISTS. The C# tool reads LMU's shared memory directly, which means
// it needs exact offsets into a large proprietary struct. Hand-transcribing
// those from the SDK header is possible and quietly wrong the moment anything
// shifts -- and the failure mode is not a crash, it is plausible garbage.
//
// So we ask the compiler instead. This is the only C++ left in the project,
// it is a build-time tool rather than part of the product, and its output goes
// into an offsets JSON keyed by the SDK header's hash. Re-run it when LMU ships
// a new SharedMemoryInterface.hpp; nothing else needs to change.
//
// Build (adjust the SDK path if LMU is installed elsewhere):
//   cl /std:c++17 /EHsc /nologo /I"<LMU>\Support\SharedMemoryInterface"
//      dump-sdk-offsets.cpp /Fe:dump-sdk-offsets.exe

// The SDK header relies on several standard headers without including them
// itself (uint8_t, std::optional, std::exchange, std::swap). These must come
// first. Order matters here.
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <optional>
#include <utility>

#include "SharedMemoryInterface.hpp"

#define OFF(type, member) static_cast<size_t>(offsetof(type, member))
#define FIELD(type, member) std::printf("    \"" #member "\": %zu,\n", OFF(type, member))

int main() {
    std::printf("{\n");
    std::printf("  \"$comment\": [\n");
    std::printf("    \"Byte offsets into LMU's shared memory, emitted by the compiler from\",\n");
    std::printf("    \"SharedMemoryInterface.hpp. Do not hand-edit: re-run tools/dump-sdk-offsets.\"\n");
    std::printf("  ],\n");

    std::printf("  \"mapName\": \"%s\",\n", LMU_SHARED_MEMORY_FILE);
#ifdef LMU_SHARED_MEMORY_EVENT
    std::printf("  \"eventName\": \"%s\",\n", LMU_SHARED_MEMORY_EVENT);
#else
    std::printf("  \"eventName\": \"\",\n"); // Current SDK has separate update gates; the reader does not use them.
#endif
    std::printf("  \"layoutSize\": %zu,\n", sizeof(SharedMemoryLayout));

    std::printf("  \"synchronization\": {\"lockMap\": \"LMU_SharedMemoryLockData\", \"lockEvent\": \"LMU_SharedMemoryLockEvent\", \"holdEvent\": \"%s\", \"dataEvent\": \"%s\"},\n",
        LMU_SHARED_MEMORY_HOLD_EVENT, LMU_SHARED_MEMORY_DATA_EVENT);
    // data -> telemetry
    const size_t data = OFF(SharedMemoryLayout, data);
    const size_t telemetry = data + OFF(SharedMemoryObjectOut, telemetry);
    std::printf("  \"telemetry\": {\n");
    std::printf("    \"base\": %zu,\n", telemetry);
    std::printf("    \"activeVehicles\": %zu,\n",
                telemetry + OFF(SharedMemoryTelemetryData, activeVehicles));
    std::printf("    \"playerVehicleIdx\": %zu,\n",
                telemetry + OFF(SharedMemoryTelemetryData, playerVehicleIdx));
    std::printf("    \"playerHasVehicle\": %zu,\n",
                telemetry + OFF(SharedMemoryTelemetryData, playerHasVehicle));
    std::printf("    \"telemInfo\": %zu,\n",
                telemetry + OFF(SharedMemoryTelemetryData, telemInfo));
    std::printf("    \"telemInfoStride\": %zu\n", sizeof(TelemInfoV01));
    std::printf("  },\n");

    // Fields within one TelemInfoV01, relative to that vehicle's entry.
    std::printf("  \"telemInfo\": {\n");
    FIELD(TelemInfoV01, mVehicleName);
    FIELD(TelemInfoV01, mTrackName);
    std::printf("    \"mVehicleNameSize\": %zu,\n", sizeof(((TelemInfoV01*)nullptr)->mVehicleName));
    std::printf("    \"mTrackNameSize\": %zu,\n", sizeof(((TelemInfoV01*)nullptr)->mTrackName));
    FIELD(TelemInfoV01, mDeltaTime);
    FIELD(TelemInfoV01, mLocalAccel);
    FIELD(TelemInfoV01, mLocalRot);
    FIELD(TelemInfoV01, mLocalRotAccel);
    FIELD(TelemInfoV01, mFuel);
    FIELD(TelemInfoV01, mFuelCapacity);
    FIELD(TelemInfoV01, mBatteryChargeFraction);
    FIELD(TelemInfoV01, mElectricBoostMotorState);
    FIELD(TelemInfoV01, mSoC);
    FIELD(TelemInfoV01, mVirtualEnergy);
    FIELD(TelemInfoV01, mRegen);
    FIELD(TelemInfoV01, mUnfilteredSteering);
    FIELD(TelemInfoV01, mUnfilteredClutch);
    FIELD(TelemInfoV01, mFilteredSteering);
    FIELD(TelemInfoV01, mFilteredClutch);
    FIELD(TelemInfoV01, mFront3rdDeflection);
    FIELD(TelemInfoV01, mRear3rdDeflection);
    FIELD(TelemInfoV01, mFrontRideHeight);
    FIELD(TelemInfoV01, mRearRideHeight);
    FIELD(TelemInfoV01, mDentSeverity);
    FIELD(TelemInfoV01, mLastImpactET);
    FIELD(TelemInfoV01, mLastImpactMagnitude);
    FIELD(TelemInfoV01, mDetached);
    std::printf("    \"mID\": %zu,\n", OFF(TelemInfoV01, mID));
    std::printf("    \"mElapsedTime\": %zu,\n", OFF(TelemInfoV01, mElapsedTime));
    std::printf("    \"mLapNumber\": %zu,\n", OFF(TelemInfoV01, mLapNumber));
    std::printf("    \"mPos\": %zu,\n", OFF(TelemInfoV01, mPos));
    std::printf("    \"mLocalVel\": %zu,\n", OFF(TelemInfoV01, mLocalVel));
    std::printf("    \"mOri\": %zu,\n", OFF(TelemInfoV01, mOri));
    std::printf("    \"mUnfilteredThrottle\": %zu,\n", OFF(TelemInfoV01, mUnfilteredThrottle));
    std::printf("    \"mUnfilteredBrake\": %zu,\n", OFF(TelemInfoV01, mUnfilteredBrake));
    std::printf("    \"mFilteredThrottle\": %zu,\n", OFF(TelemInfoV01, mFilteredThrottle));
    std::printf("    \"mFilteredBrake\": %zu,\n", OFF(TelemInfoV01, mFilteredBrake));
    std::printf("    \"mGear\": %zu,\n", OFF(TelemInfoV01, mGear));
    std::printf("    \"mVehicleClass\": %zu,\n", OFF(TelemInfoV01, mVehicleClass));
    std::printf("    \"mFrontTireCompoundName\": %zu,\n", OFF(TelemInfoV01, mFrontTireCompoundName));
    std::printf("    \"mRearTireCompoundName\": %zu,\n", OFF(TelemInfoV01, mRearTireCompoundName));
    std::printf("    \"compoundNameSize\": %zu,\n", sizeof(((TelemInfoV01*)nullptr)->mFrontTireCompoundName));
    std::printf("    \"mWheel\": %zu,\n", OFF(TelemInfoV01, mWheel));
    std::printf("    \"wheelStride\": %zu,\n", sizeof(TelemWheelV01));
    std::printf("    \"vect3Stride\": %zu,\n", sizeof(TelemVect3));
    std::printf("    \"vect3ComponentSize\": %zu\n", sizeof(((TelemVect3*)nullptr)->x));
    std::printf("  },\n");

    // Fields within one wheel, relative to that wheel's entry.
    std::printf("  \"wheel\": {\n");
    FIELD(TelemWheelV01, mSuspensionDeflection);
    FIELD(TelemWheelV01, mRideHeight);
    FIELD(TelemWheelV01, mSuspForce);
    FIELD(TelemWheelV01, mTireLoad);
    FIELD(TelemWheelV01, mWheelYLocation);
    std::printf("    \"mBrakeTemp\": %zu,\n", OFF(TelemWheelV01, mBrakeTemp));
    std::printf("    \"mTemperature\": %zu,\n", OFF(TelemWheelV01, mTemperature));
    std::printf("    \"mWear\": %zu,\n", OFF(TelemWheelV01, mWear));
    std::printf("    \"mRotation\": %zu,\n", OFF(TelemWheelV01, mRotation));
    std::printf("    \"mStaticUndeflectedRadius\": %zu,\n", OFF(TelemWheelV01, mStaticUndeflectedRadius));
    std::printf("    \"mVerticalTireDeflection\": %zu,\n", OFF(TelemWheelV01, mVerticalTireDeflection));
    std::printf("    \"mFlat\": %zu,\n", OFF(TelemWheelV01, mFlat));
    std::printf("    \"mDetached\": %zu,\n", OFF(TelemWheelV01, mDetached));
    std::printf("    \"mTireCarcassTemperature\": %zu,\n", OFF(TelemWheelV01, mTireCarcassTemperature));
    std::printf("    \"mTireInnerLayerTemperature\": %zu,\n", OFF(TelemWheelV01, mTireInnerLayerTemperature));
    std::printf("    \"mCompoundIndex\": %zu,\n", OFF(TelemWheelV01, mCompoundIndex));
    std::printf("    \"mCompoundType\": %zu\n", OFF(TelemWheelV01, mCompoundType));
    std::printf("  },\n");

    // data -> scoring
    const size_t scoring = data + OFF(SharedMemoryObjectOut, scoring);
    std::printf("  \"scoring\": {\n");
    std::printf("    \"base\": %zu,\n", scoring);
    std::printf("    \"scoringInfo\": %zu,\n",
                scoring + OFF(SharedMemoryScoringData, scoringInfo));
    std::printf("    \"vehScoringInfo\": %zu,\n",
                scoring + OFF(SharedMemoryScoringData, vehScoringInfo));
    std::printf("    \"vehScoringInfoStride\": %zu\n", sizeof(VehicleScoringInfoV01));
    std::printf("  },\n");

    std::printf("  \"scoringInfo\": {\n");
    FIELD(ScoringInfoV01, mCurrentET);
    FIELD(ScoringInfoV01, mInRealtime);
    FIELD(ScoringInfoV01, mGamePhase);
    std::printf("    \"mTrackName\": %zu,\n", OFF(ScoringInfoV01, mTrackName));
    std::printf("    \"mTrackNameSize\": %zu,\n", sizeof(((ScoringInfoV01*)nullptr)->mTrackName));
    std::printf("    \"mNumVehicles\": %zu,\n", OFF(ScoringInfoV01, mNumVehicles));
    std::printf("    \"mSession\": %zu,\n", OFF(ScoringInfoV01, mSession));
    std::printf("    \"mLapDist\": %zu\n", OFF(ScoringInfoV01, mLapDist));
    std::printf("  },\n");

    std::printf("  \"vehScoringInfo\": {\n");
    FIELD(VehicleScoringInfoV01, mControl);
    std::printf("    \"mID\": %zu,\n", OFF(VehicleScoringInfoV01, mID));
    std::printf("    \"mVehicleName\": %zu,\n", OFF(VehicleScoringInfoV01, mVehicleName));
    std::printf("    \"mVehicleNameSize\": %zu,\n",
                sizeof(((VehicleScoringInfoV01*)nullptr)->mVehicleName));
    std::printf("    \"mIsPlayer\": %zu,\n", OFF(VehicleScoringInfoV01, mIsPlayer));
    std::printf("    \"mLapDist\": %zu,\n", OFF(VehicleScoringInfoV01, mLapDist));
    std::printf("    \"mTotalLaps\": %zu\n", OFF(VehicleScoringInfoV01, mTotalLaps));
    std::printf("  },\n");

    std::printf("  \"generic\": {\n");
    const size_t generic = data + OFF(SharedMemoryObjectOut, generic);
    std::printf("    \"optionsLocation\": %zu,\n", generic + OFF(SharedMemoryGeneric, appInfo) + OFF(ApplicationStateV01, mOptionsLocation));
    std::printf("    \"base\": %zu,\n", generic);
    std::printf("    \"gameVersion\": %zu\n", generic + OFF(SharedMemoryGeneric, gameVersion));
    std::printf("  }\n");
    std::printf("}\n");
    return 0;
}
