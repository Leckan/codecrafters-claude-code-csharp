using System.ClientModel;
using OpenAI;
using OpenAI.Chat;
using System;
using System.Collections.Generic;
using System.Text.Json;
using OpenAI.Responses;
using System.IO;
using System.Diagnostics;

if (args.Length < 2 || args[0] != "-p")
{
    throw new Exception("Usage: program -p <prompt>");
}

var prompt = args[1];

if (string.IsNullOrEmpty(prompt))
{
    throw new Exception("Prompt must not be empty");
}

var apiKey = Environment.GetEnvironmentVariable("OPENROUTER_API_KEY");
var baseUrl = Environment.GetEnvironmentVariable("OPENROUTER_BASE_URL") ?? "https://openrouter.ai/api/v1";

if (string.IsNullOrEmpty(apiKey))
{
    throw new Exception("OPENROUTER_API_KEY is not set");
}

ChatTool readTool = ChatTool.CreateFunctionTool(
    functionName: "Read",
    functionDescription: "Read and return the contents of a file",
    functionParameters: BinaryData.FromBytes("""
    {
      "type": "object",
      "properties": {
        "file_path": {
          "type": "string",
          "description": "The path to the file to read"
        }
      },
      "required": ["file_path"]
      }
    """u8.ToArray())
);

ChatTool writeTool = ChatTool.CreateFunctionTool(
    functionName: "Write",
    functionDescription: "Write content to a file",
    functionParameters: BinaryData.FromBytes("""
    {
      "type": "object",
      "required": ["file_path", "content"],
      "properties": {
        "file_path": {
          "type": "string",
          "description": "The path of the file to write to"
        },
        "content": {
          "type": "string",
          "description": "The content to write to the file"
        }
      }
    }
    """u8.ToArray())
);



ChatTool bashTool = ChatTool.CreateFunctionTool(
    functionName: "Bash",
    functionDescription: "Execute a shell command",
    functionParameters: BinaryData.FromBytes("""
    {
      "type": "object",
      "required": ["command"],
      "properties": {
        "command": {
          "type": "string",
          "description": "The command to execute"
        }
      }
    }
    """u8.ToArray())
);


var client = new ChatClient(
    model: "anthropic/claude-haiku-4.5",
    credential: new ApiKeyCredential(apiKey),
    options: new OpenAIClientOptions { Endpoint = new Uri(baseUrl) }
);


List<ChatMessage> messages = [new UserChatMessage(prompt),];
ChatCompletionOptions options = new()
{
    Tools = { readTool, writeTool, bashTool },
};

bool requiresAction;
do
{
    requiresAction = false;
    ChatCompletion response = client.CompleteChat(messages, options);



    switch (response.FinishReason)
    {
        case ChatFinishReason.Stop:
            {
                messages.Add(new AssistantChatMessage(response));
                if (response.Content == null || response.Content.Count == 0)
                {
                    throw new Exception("No choices in response");
                }
                // You can use print statements as follows for debugging, they'll be visible when running tests.
                //Console.Error.WriteLine("Logs from your program will appear here!");
                // TODO: Uncomment the line below to pass the first stage
                Console.Write(response.Content[0].Text);
                break;
            }
        case ChatFinishReason.ToolCalls:
            {
                messages.Add(new AssistantChatMessage(response));
                foreach (ChatToolCall toolCall in response.ToolCalls)
                {
                    switch (toolCall.FunctionName)
                    {
                        case "Read":
                            {
                                using JsonDocument argumentsJson = JsonDocument.Parse(toolCall.FunctionArguments);
                                bool hasFilePath = argumentsJson.RootElement.TryGetProperty("file_path", out JsonElement filePath);

                                if (!hasFilePath)
                                {
                                    throw new ArgumentNullException(nameof(filePath), "The file path is required.");
                                }
                                //Console.WriteLine(filePath.GetString());
                                if (File.Exists(filePath.GetString())) // Good practice to prevent crashes
                                {
                                    string toolResult = File.ReadAllText(filePath.GetString());
                                    //Console.WriteLine(toolResult);
                                    messages.Add(new ToolChatMessage(toolCall.Id, toolResult));
                                }
                                break;
                            }
                        case "Write":
                            {
                                string toolResult = "";
                                using JsonDocument argumentsJson = JsonDocument.Parse(toolCall.FunctionArguments);
                                bool hasFilePath = argumentsJson.RootElement.TryGetProperty("file_path", out JsonElement filePath);
                                bool hasContent = argumentsJson.RootElement.TryGetProperty("content", out JsonElement fileContent);

                                try
                                {
                                    File.WriteAllText(filePath.GetString(), fileContent.GetString());
                                    toolResult = "File written successfully: " + filePath.GetString();
                                }
                                catch (Exception e)
                                {
                                    throw new Exception("Failure to Write File");
                                }
                                messages.Add(new ToolChatMessage(toolCall.Id, toolResult));

                                break;
                            }
                        case "Bash":
                            {
                                string toolResult = "";
                                using JsonDocument argumentsJson = JsonDocument.Parse(toolCall.FunctionArguments);
                                bool hasCommand = argumentsJson.RootElement.TryGetProperty("command", out JsonElement command);

                                string escapedArgs = command.GetString().Replace("\"", "\\\"");

                                var processStartInfo = new ProcessStartInfo
                                {
                                    FileName = "/bin/bash",
                                    Arguments = $"-c \"{escapedArgs}\"",
                                    RedirectStandardOutput = true,
                                    RedirectStandardError = true,
                                    UseShellExecute = false,
                                    CreateNoWindow = true
                                };

                                using var process = new Process { StartInfo = processStartInfo };

                                process.Start();

                                // Read streams before waiting to prevent deadlocks
                                toolResult = process.StandardOutput.ReadToEnd();
                                string error = process.StandardError.ReadToEnd();

                                process.WaitForExit();

                                if (process.ExitCode != 0)
                                {
                                    throw new Exception($"Error: {error}");
                                }

                                messages.Add(new ToolChatMessage(toolCall.Id, toolResult));


                                break;
                            }
                        default:
                            {
                                // Handle other unexpected calls.
                                throw new NotImplementedException();
                            }

                    }
                }
                requiresAction = true;
                break;
            }
        case ChatFinishReason.Length:
            throw new NotImplementedException("Incomplete model output due to MaxTokens parameter or token limit exceeded.");

        case ChatFinishReason.ContentFilter:
            throw new NotImplementedException("Omitted content due to a content filter flag.");

        case ChatFinishReason.FunctionCall:
            throw new NotImplementedException("Deprecated in favor of tool calls.");

        default:
            throw new NotImplementedException(response.FinishReason.ToString());
    }
} while (requiresAction);





