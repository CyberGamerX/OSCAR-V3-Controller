using System;
using UnityEngine;

public class OpenSerial : MonoBehaviour
{
    public void OnClick()
    {
        Connect();
    }

    [SerializeField] private SerialCommunication communication;

    public async void Connect()
    {
        try
        {
            await communication.ConnectAsync("COM6");

            SerialCommunication.Response response = await communication.CallFunctionAsync("StopAcquisition");

            Debug.Log("Successfully connected to Arduino.");
        }
        catch (Exception exception)
        {
            Debug.LogError(exception.Message);
        }
    }

    void OnDestroy()
    {
        communication.Disconnect();
    }
}
