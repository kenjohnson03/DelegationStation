# UpdateProcessingFields WebJob

In this release, UpdateDevices will start setting separate fields when it successfully processes enrolled devices.
This webjob is intended to update existing devices that previously enrolled with an approximation of the related settings.

## Configuration

The webjob will leverage the existing configuration settings in the WebApp, but will also require these additional environment variables.
If they are not present, the job will fail.

| Variable | Description |
| --- | --- |
| `UPDATE_PROCESSING_FIELDS_BATCH_SIZE` | Required positive integer; maximum number of devices per run. |
| `UPDATE_PROCESSING_FIELDS_MIGRATION_ID` | Required nonempty string written to visited devices. |


## WebJob Setup

### Initial tuning
Recommend doing the first few runs to get a general idea of how long it takes to process the `UPDATE_PROCESSING_FIELDS_BATCH_SIZE` of devices.

| Setting | Value |
| --- | --- |
| Type | Triggered |
| Triggers | Manual |

### Post-tuning
Recommend setting it to run every 4 hours, adjusting the batch size to be just under that.
The goal is that if there was an error that caused the job to stop, it will get restarted without too much downtime in between.
But also, we don't want to it kicking off too frequently when there's no more devices to process.

| Setting | Value |
| --- | --- |
| Type | Triggered |
| Triggers | Scheduled |
| NCRONTAB Expression | {second} {minute} {hour} {day} {month} {day-of-week} |

## Two-Phase Operations

The initial migration period should occur prior to the updated software being deployed.

The second period will be after the software is deployed to pick up any devices that were enrolled between the first period and the software update.
You will need to set a new `UPDATE_PROCESSING_FIELDS_MIGRATION_ID` before this period.

## Description

Each run will retrieve a configurable number of devices in the database oldest entered first that matches the following criteria:
- No MigrationID set or the MigrationID does not match the current MigrationID, AND
- Device does not have a ProcessingState of Processed
- Device Status is not Deleting

For each of those devices, it will use Graph to query InTune for the newest enrolled match based on Make, Model, SerialNumber.

A match with an enrollment date sets:

| Field | Value |
| --- | --- |
| `MigrationID` | Configured migration ID |
| `ProcessingStatus` | `Processed` |
| `LastSeenEnrollmentUTC` | Newest Intune enrollment date in UTC |
| `LastProcessingAttemptUTC` | Same enrollment date |
| `SuccessfullyProcessedUTC` | Same enrollment date |

In this scenario, we do not know if DelegationStation successfully processed the devices, but we are assuming they did if there are no newer enrollments.

If there is no matching enrollment, only the MigrationID is set so the device is not revisited during this phase.

If the device object has been modified between the initial retrieval and saving the update, the changes will be discarded and the device will get retried in the next run.
