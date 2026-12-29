# Special Instructions 

Instructions for updating from v2.4 to v2.5.

# Pre-Downtime

## Staging
Staging work can be completed in advance without impacting production deployment.

### Create System Settings in DB
- Add the SeedSystemSettings webjob to the Delegation Station webapp as manually triggered job.
- Run the SeedSystemSettings webjob.
- Check logs to verify it completed successfully.
- Verify settings in CosmosDB.  Adjust initial settings if desired.

## Deployment


### Configure Banner Notification

- Use notepad to create a text file called maintenance-banner.txt
    - Enter the following text and save in your Downloads file:
    ```text
    red
    ATTN:  Delegation Station update is in progress.  There will be a temporary delay of CorpID sync services during the update, but post-enrollment processing will still be active.      
    ```
- Bring up an Explorer window and open up the Downloads directory. 
- In the DS webapp in the Azure Portal, Go to Advanced Tools.
    - Click on Debug console in the menu
    - Go into site/wwwroot/wwwroot
- From the explorer window, drag maintenance-banner.txt into the window
- Users should see the updated banner shortly


# Downtime Begins

## Disable CorpIDSync Functions

- In the function, under **Settings**, go to **Environment Variables**
    - Search for 'Trigger'
    - Click on **Show Values**
    - Make a note if the frequency of the function doesn't match the following as you will need to adjust some of the steps accordingly:
        - AddDevicesTriggerTime - every 5 minutes
        - DeleteDevicesTriggerTime - every 5 minutes
        - ConfirmSyncTriggerTime - every 4 hours
        - ReconcileSyncStateTriggerTime - every 12 hours
        - CorpIDAuditTriggerTime - every 4 hours
    - Click on Advanced Edit
        - Add the following entries to the end: 
```json
        {  "name": "AzureWebJobs.AddNewDevices.Disabled", "value": "1", "slotSetting": false  },  
        {  "name": "AzureWebJobs.ConfirmSync.Disabled", "value": "1", "slotSetting": false  },  
        {  "name": "AzureWebJobs.CorpIDAudit.Disabled", "value": "1", "slotSetting": false  },  
        {  "name": "AzureWebJobs.DeviceDeletion.Disabled", "value": "1", "slotSetting": false  },  
        {  "name": "AzureWebJobs.ReconcileSyncState.Disabled", "value": "1", "slotSetting": false  }
```

- Click on **Add**
- Search for 'Disabled' to verify you see them but DO NOT click Apply yet.
- In a new tab, on the function page under **Development Tools**, go to **Console**
    - Check the current time (which is in UTC):  `date /T`
    - `cd ../../LogFiles/Application/Functions/Host`
    -  `ls -ltrh \*.log`
    - You are interested in the latest log, which will be at the bottom. Replace <logfile> in the steps below with that file name.  These commands will return the last start/stop of each function.
    - `grep Execut <logfile> | grep Reconcile`
        - This function shouldn't have any work to do, but to be safe make sure it ran and completed within the last 12 hours.
    - `grep Execut <logfile> | grep Confirm`
        - Make sure this function has run and completed within the last 4 hours.  If it's about to trigger again, let it run and the check again.
    - `grep Execut <logfile> | grep -e Add -e Delet`
        - This will be tricky since they run frequently but the goal is to see if you can find a window when neither is running.
- On the AppSettings screen, click on **Apply** to disable all CorpIDSync functions. 
- **Do not proceed** until you have confirmed no function is actively running.

## Deploy Updated Software
- Deploy v2.5 software to both function apps and the webapp.
- After deployment, you may need to re-disable the CorpID apps. 

## Check CorpID counter and adjust for drift
### Manually kick off the CorpIDAudit function and confirm:

- It is able to successfully query graph for the CorpID count.
- Scan through logs to verify no other errors requiring immediate attention are seen.

Kick off the other functions one at a time to verify they function.  Make sure they run to completion.

### Modify CorpID counter and related settings

If you've observed some drift with the CorpID counter you can make adjustments while the software is disabled.

- If we have a reserved count of > 0, it should be safe to reset it to 0.
- If Devices in Synced State > DS CorpIDCount, we should set the CorpIDCount == Synced State.
- If Corporate Identifiers in Intune > DS CorpIDCount, we should set CorpIDCount == # in Intune.


## Validate Deployment

### WebApp
#### DS Admin
- Verify that the System Settings screen is accessible.
- Verify you can successfully edit the Max Corporate Identifiers (maybe decrease by one) and verify it changes on the System Status page.  

#### Non-DS Admin
- Verify you cannot see the System Settings screen.
- Verify you cannot access the /SystemSettings path.

### UpdateDevices

### CorpIDSync
From the portal, manually kick off test runs of each function to verify they are are correctly pulling values from the database.

## Cleanup Environment Variables
You can safely delete the following environment variables:

### WebApp
- CORPID_WARNING_THRESHOLD_PERCENT
- MAX_CORPIDS_ALLOWED

### CorpIDSync
- CORPID_WARNING_THRESHOLD_PERCENT
- MAX_CORPIDS_ALLOWED
- MAX_CORPID_RETRIES
- SyncIntervalHours
- AddDeviceBatchSize
- ReconcileSyncBatchSize

# End Downtime 
### Re-enable CorpIDSync functions

- In the function, under **Settings**, go to **Environment Variables**
- Search for 'Disabled'.
- Delete each of the settings we added earlier to disable the functions.
- Click 'Apply'
- Verify AddNewDevices and DeviceDeletion kick off on their own within the next five minutes.  (Verify the other functions later as they have a longer window.)


# Post-deployment Cleanup

# Rollback Instructions

- If removed, add back the environment variables above.
- Redeploy v2.4.


