using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class SetHardwareOffset : MonoBehaviour
{
    [SerializeField] private SerialCommunication communication;
    public TMP_InputField inputField;
    public void SetOffset()
    {
        int value = int.Parse(inputField.text);
        SetOffset(1, value);
    }

    public async void SetOffset(int sensorNumber, int offset)
    {
        try
        {
            var response = await communication.CallFunctionAsync("SetHardwareOffset", sensorNumber, offset);

            if (response.Success)
            {
                int actualOffset = response.GetInt(0);
                Debug.Log($"Sensor {sensorNumber} hardware offset set to {actualOffset}");
            }
            else
            {
                Debug.LogWarning($"Failed to set hardware offset: {response.Error}");
            }
        }
        catch (Exception ex)
        {
            Debug.LogError($"Hardware offset request failed: {ex.Message}");
        }
    }
}
